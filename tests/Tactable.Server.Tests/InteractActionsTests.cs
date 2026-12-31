using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Geometry;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class InteractActionsTests
{
    [Fact]
    public void BattleReportUsesTheCurrentHealthLimitAndKeepsDamageThenRecovery()
    {
        var room = NewRoom(surge: 1);
        var rules = Context(room, new RuleBatch("生命"));
        var figure = room.Board.Figures[0] with { Health = 6 };
        room.Board.Figures[0] = figure;
        FigureDamage.ApplyDamage(rules, figure.Id, 4);
        FigureDamage.RecoverDamage(rules, figure.Id, 2);
        var summary = BattleReport.Figure("步兵", figure, ActionEngine.Unit(room, figure),
            rules.TakeChanges(figure.Id), null, id => id);
        Assert.Equal("步兵受4伤害，生命6→2，恢复2伤害，生命2→4", summary);
    }

    [Fact]
    public void OnlyVisibleResultsFoldTheirOwnCompletionAcrossReloadAndUndo()
    {
        var room = NewRoom(surge: 1);
        var rules = Context(room, new RuleBatch("结算"));
        var figure = room.Board.Figures[0];
        FigureDamage.ApplyDamage(rules, figure.Id, 2, "only:p2");
        var damage = rules.TakeChanges(figure.Id);
        var summary = BattleReport.Figure("步兵", figure, ActionEngine.Unit(room, figure), damage, null, id => id);
        Assert.Equal("步兵受2伤害，生命5→3", summary);
        var order = rules.NextOrder();
        rules.Log("effect.result", "步兵受伤", "only:p2", changes: damage, summary: summary, resultOrder: order);
        rules.Log("effect.execute", "同名生效", summary: "", resultOrder: order);
        rules.Log("effect.execute", "同名生效", summary: "", resultOrder: rules.NextOrder());
        FigureDamage.RecoverDamage(rules, figure.Id, 2);

        room.Log.Add(new(1, DateTimeOffset.UtcNow, "p2", "旧记录", false) { BatchId = "batch" });
        room = CampaignSettlementRules.AppendLogs(room, rules.Logs);
        var saved = JsonSerializer.Serialize(room.Log, Database.Json);
        room = room with { Log = JsonSerializer.Deserialize<List<LogEntry>>(saved, Database.Json)! };
        var visible = StoryVisibility.Log(room, "p2", []);
        Assert.Equal(new string?[] { null, summary, "", null }, visible.Select(row => row.Summary));
        var wire = JsonSerializer.Serialize(visible, Database.Json);
        Assert.DoesNotContain("resultOrder", wire);
        Assert.DoesNotContain("facts", wire);
        Assert.DoesNotContain("before", wire);
        foreach (var seat in new string?[] { null, "p1" })
        {
            var other = StoryVisibility.Log(room, seat, []);
            Assert.All(other, row => Assert.Null(row.Summary));
            Assert.DoesNotContain("步兵", JsonSerializer.Serialize(other, Database.Json));
        }

        room = RoomService.RecordOperation(room, "p2", "撤销", undoneSeq: 1);
        Assert.Contains(StoryVisibility.Log(room, "p2", []), row => row.Undone && row.Summary == summary);
        room.Log.RemoveRange(0, 2);
        Assert.Null(StoryVisibility.Log(room, "p2", [])[0].Summary);
    }

    [Fact]
    public void EventDamagePrecedesSummaryRecoveryWithoutExposingPrivateChanges()
    {
        var room = NewRoom(surge: 1);
        var batch = new RuleBatch("事件");
        var rules = Context(room, batch);
        var id = room.Board.Figures[0].Id;
        FigureDamage.ApplyDamage(rules, id, 2);
        rules.Log("story.trigger", "机关造成伤害", changes: rules.TakeChanges(id));
        rules.Note(new("token.remove", TokenId: "隐藏物件", Audience: "p1"));
        FigureDamage.RecoverDamage(rules, id, 2);
        room.Log.Add(new(1, DateTimeOffset.UtcNow, "p2", "完成互动", false)
        {
            BatchId = batch.Id, Changes = rules.TakeChanges()
        });
        room = CampaignSettlementRules.AppendLogs(room, rules.Logs);

        foreach (var seat in new string?[] { "p2", null, "p1" })
        {
            var log = StoryVisibility.Log(room, seat, []);
            var damage = Assert.Single(log[1].Changes!);
            Assert.Equal("damage", damage.Kind);
            Assert.Equal(1, damage.Order);
            var summary = log[0].Changes!;
            if (seat == "p1")
                Assert.Equal(2, Assert.Single(summary, c => c.Kind == "token.remove").Order);
            else
                Assert.Single(summary);
            var heal = Assert.Single(summary, c => c.Kind == "heal");
            Assert.Equal(2, heal.Amount);
            Assert.Equal(seat == "p1" ? 3 : 2, heal.Order);
        }
    }

    [Fact]
    public async Task PassiveSelfRestrictionBlocksDoorAndPickupWithoutSpendingAction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var effect = new EffectDef("no-interaction", 1, new("unit", "p1-unit-1"), "passive",
            [RuleTiming.InteractCheck], [new("blockInteraction")]);
        var package = demo with { Id = "locked-interaction-test", Effects = [effect] };
        using var response = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));

        var roomId = await TableSession.Create(http, token, packageId: package.Id);
        await using var session = new TableSession(app);
        await session.Join(roomId, "守备队", "p1", token);
        var placed = await session.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figure = placed.Figures[0];
        var figureId = figure.Id;
        var door = Assert.Single(placed.Map.Edges, edge => edge.Kind == "door");
        await session.Apply(new { type = "figure.move", figureId, x = 5, y = 4 }, token);
        var withMarker = await session.Apply(new { type = "token.place", label = "校验标记", x = 5, y = 4 }, token);
        var marker = Assert.Single(withMarker.Tokens, item => item.Label == "校验标记");
        var active = await session.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);

        var available = Assert.Single(active.Action.Available, option => option.Type == "interact");
        Assert.False(available.Enabled);
        Assert.Empty(available.TargetIds!);
        var interact = new { type = "interact", figureId, target = new { kind = "door", id = door.Id } };
        var manualDoor = new { type = "door.toggle", figureId, edgeId = door.Id };
        var pickup = new { type = "token.pickup", figureId, tokenId = marker.Id };
        Assert.Equal("该棋子当前不能互动", (await session.Do(interact, token)).Error);
        Assert.Equal("该棋子当前不能互动", (await session.Do(manualDoor, token)).Error);
        Assert.Equal("该棋子当前不能互动", (await session.Do(pickup, token)).Error);
        Assert.Equal(2, active.Action.ActionsLeft);
        var moved = await session.Apply(new { type = "action.move" }, token);
        Assert.Equal(1, moved.Action.ActionsLeft);
        Assert.False(Assert.Single(moved.Map.Edges, edge => edge.Id == door.Id).Open);
        Assert.Null(Assert.Single(moved.Tokens, item => item.Id == marker.Id).CarrierFigureId);
    }

    [Fact]
    public void StoryGroupSuppressesOnlyItsOwnUnitEffectsAcrossRounds()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), new("p2", null, null, null, null), null, null));
        var unit = Assert.Single(room.Package.Units);
        var effect = new EffectDef("no-interaction", 1, new("unit", unit.Id), "passive",
            [RuleTiming.InteractCheck], [new("blockInteraction")]);
        var stats = new StoryGroupStats { SuppressedEffectIds = [effect.Id] };
        var scene = Assert.Single(room.Package.Scenarios);
        var group = new StoryGroup("scout", unit.Id, "p2", false, null, [[0, 0]]) { Stats = stats };
        var script = scene.Script! with { Setup = new([group], null, null, null, null, null) };
        var package = room.Package with { Scenarios = [scene with { Script = script }], Effects = [effect] };
        var maps = package.Maps.ToDictionary(map => map.Id);
        StoryValidation.Validate(package, maps);
        StoryValidation.Validate(package with { Effects = [] }, maps);

        room = room with { Package = package };
        var scout = room.Board.Figures[0];
        room.Board.Story!.GroupStats.Add(scout.GroupId, stats);
        BoardActions.AddGroup(room.Board, unit, "p2", "巡逻兵");
        var patrol = room.Board.Figures[1] = room.Board.Figures[1] with { X = 1, Y = 1 };

        room = Restore(room);
        room.Board.Round++;
        Assert.Null(EffectRuntime.InteractionBlocked(room, room.Board, scout));
        Assert.Equal("该棋子当前不能互动", EffectRuntime.InteractionBlocked(room, room.Board, patrol));
    }

    [Fact]
    public void PassiveAuraChecksHostilityDistanceAndIndividualCost()
    {
        var original = NewRoom(surge: 0);
        var squad = original.Package.Units[0] with
        {
            Id = "scout-squad", Figures = 2, Cost = 9, ReinforceCost = 4
        };
        var guard = squad with { Id = "officer", Figures = 1, Cost = 7 };
        var source = original.Board.Figures[0];
        var effect = new EffectDef("jamming-field", 1, new("unit", source.UnitDefId), "passive",
            [RuleTiming.InteractCheck],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"blockInteraction","target":{"kind":"context","selector":"interact.figure","objectKind":"figure","relation":"enemy","range":2}}""",
                Database.Json)!])
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"compare","ref":"interact.figureCost","operator":"lte","value":6}""", Database.Json)
        };
        var room = original with
        {
            Package = original.Package with { Units = [.. original.Package.Units, squad, guard], Effects = [effect] }
        };
        BoardActions.AddGroup(room.Board, squad, "p1", "侦察组");
        BoardActions.AddGroup(room.Board, guard, "p1", "军官");
        var scouts = room.Board.Figures.Where(item => item.UnitDefId == squad.Id).ToArray();
        var officer = room.Board.Figures.Single(item => item.UnitDefId == guard.Id);
        Place(scouts[0] with { X = 1, Y = 0 });
        Place(scouts[1] with { X = 3, Y = 0 });
        Place(officer with { X = 1, Y = 1 });

        Assert.Equal("该棋子当前不能互动", Blocked(scouts[0].Id));
        Assert.Null(Blocked(scouts[1].Id));
        Assert.Null(Blocked(officer.Id));
        Assert.Null(Blocked(source.Id));
        Place(source with { Defeated = true });
        Assert.Null(Blocked(scouts[0].Id));

        void Place(FigureView updated) =>
            room.Board.Figures[room.Board.Figures.FindIndex(item => item.Id == updated.Id)] = updated;
        string? Blocked(string id) =>
            EffectRuntime.InteractionBlocked(room, room.Board, room.Board.Figures.Single(item => item.Id == id));
    }

    [Fact]
    public void PassiveControlRestrictionChecksHostilityDistanceAndIndividualCost()
    {
        var room = NewRoom(surge: 0);
        var watcher = room.Package.Units[0] with { Id = "watcher", Figures = 1, Cost = 5 };
        var squad = watcher with { Id = "scout-squad", Figures = 2, Cost = 10, ReinforceCost = 6 };
        var officer = watcher with { Id = "officer", Figures = 1, Cost = 7 };
        var effect = new EffectDef("control-field", 1, new("unit", watcher.Id), "passive",
            [RuleTiming.ControlCheck],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"blockControl","target":{"kind":"context","selector":"control.figure","objectKind":"figure","relation":"enemy","range":3}}""",
                Database.Json)!])
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"compare","ref":"control.figureCost","operator":"lte","value":6}""", Database.Json)
        };
        room = room with
        {
            Package = room.Package with { Units = [.. room.Package.Units, watcher, squad, officer], Effects = [effect] }
        };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        BoardActions.AddGroup(room.Board, watcher, "p2", "观察组");
        BoardActions.AddGroup(room.Board, squad, "p1", "侦察组");
        BoardActions.AddGroup(room.Board, officer, "p1", "军官组");
        BoardActions.AddGroup(room.Board, squad, "p2", "友方侦察组");
        var source = room.Board.Figures.Single(item => item.UnitDefId == watcher.Id);
        var cheapEnemy = room.Board.Figures.First(item => item.UnitDefId == squad.Id && item.Owner == "p1");
        var expensiveEnemy = room.Board.Figures.Single(item => item.UnitDefId == officer.Id);
        var friendly = room.Board.Figures.First(item => item.UnitDefId == squad.Id && item.Owner == "p2");
        Place(source with { X = 0, Y = 0 });
        Place(cheapEnemy with { X = 3, Y = 0 });
        Place(expensiveEnemy with { X = 1, Y = 1 });
        Place(friendly with { X = 1, Y = 0 });
        var farEnemy = cheapEnemy with { Id = "far-enemy", X = 4, Y = 0 };
        room.Board.Figures.Add(farEnemy);

        Assert.True(Blocked(cheapEnemy.Id));
        Assert.False(Blocked(expensiveEnemy.Id));
        Assert.False(Blocked(friendly.Id));
        Assert.False(Blocked(source.Id));
        Assert.False(Blocked(farEnemy.Id));

        bool Blocked(string id) => EffectRuntime.ControlBlocked(room, room.Board,
            room.Board.Figures.Single(item => item.Id == id));
        void Place(FigureView updated) =>
            room.Board.Figures[room.Board.Figures.FindIndex(item => item.Id == updated.Id)] = updated;
    }

    [Fact]
    public async Task AdjacentDoorOpensThroughSignalRAndCanBeUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var session = new TableSession(app);
        await session.Join(roomId, "守卫", "p1", token);
        var group = await session.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = group.Figures[0].Id;
        var door = Assert.Single(group.Map.Edges, edge => edge.Kind == "door");
        var interact = new { type = "interact", figureId, target = new { kind = "door", id = door.Id } };

        Assert.Equal("请先开始激活", (await session.Do(interact, token)).Error);
        await session.Apply(new { type = "figure.move", figureId, x = 4, y = 4 }, token);
        var distant = await session.Apply(new { type = "activation.start", groupId = group.Figures[0].GroupId, figureId }, token);
        var unavailable = Assert.Single(distant.Action.Available, option => option.Type == "interact");
        Assert.False(unavailable.Enabled);
        Assert.Empty(unavailable.TargetIds!);
        Assert.Equal("目标不在互动范围内或当前不能互动", (await session.Do(interact, token)).Error);
        await session.Apply(new { type = "action.move" }, token);
        var adjacent = await session.Apply(new { type = "figure.move", figureId, x = 5, y = 4 }, token);
        var available = Assert.Single(adjacent.Action.Available, option => option.Type == "interact");
        Assert.True(available.Enabled);
        Assert.Equal(door.Id, Assert.Single(available.TargetIds!));
        var opened = await session.Apply(interact, token);
        Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == door.Id).Open);
        Assert.Equal(0, opened.Action.ActionsLeft);

        await using var reconnected = new TableSession(app, session.PlayerId);
        var latest = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal(opened.Seq, latest.Seq);
        Assert.True(Assert.Single(latest.Map.Edges, edge => edge.Id == door.Id).Open);
        var restored = await reconnected.Apply(new { type = "undo" }, token);
        Assert.False(Assert.Single(restored.Map.Edges, edge => edge.Id == door.Id).Open);
        Assert.Equal(1, restored.Action.ActionsLeft);
    }

    [Fact]
    public async Task PickupAndInteractSpendTheSameActivationActions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var session = new TableSession(app);
        await session.Join(roomId, "守卫", "p1", token);
        var group = await session.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figure = group.Figures[0];
        var door = Assert.Single(group.Map.Edges, edge => edge.Kind == "door");
        await session.Apply(new { type = "figure.move", figureId = figure.Id, x = 5, y = 4 }, token);
        var placed = await session.Apply(new { type = "token.place", label = "任务标记", x = 5, y = 4 }, token);
        var marker = Assert.Single(placed.Tokens, item => item.Label == "任务标记");
        var pickup = new { type = "token.pickup", figureId = figure.Id, tokenId = marker.Id };
        Assert.Equal("请先开始激活", (await session.Do(pickup, token)).Error);

        await session.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);
        var picked = await session.Apply(pickup, token);
        Assert.Equal(1, picked.Action.ActionsLeft);
        Assert.Equal(figure.Id, Assert.Single(picked.Tokens, item => item.Id == marker.Id).CarrierFigureId);

        var opened = await session.Apply(new { type = "interact", figureId = figure.Id, target = new { kind = "door", id = door.Id } }, token);
        Assert.Equal(0, opened.Action.ActionsLeft);
        Assert.Equal("请先开始激活", (await session.Do(pickup, token)).Error);

        await session.Apply(new { type = "undo" }, token);
        var restored = await session.Apply(new { type = "undo" }, token);
        Assert.Equal(2, restored.Action.ActionsLeft);
        Assert.Null(Assert.Single(restored.Tokens, item => item.Id == marker.Id).CarrierFigureId);
    }

    [Fact]
    public async Task InteractionChoiceResumesAfterRestartAndUndoesTheWholeBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string doorId;
        long seq;
        string choiceId;
        var timings = new List<string>();
        void Observe(TactableApp app)
        {
            var hooks = app.Services.GetRequiredService<RuleHooks>();
            foreach (var timing in new[] { RuleTiming.InteractAfter, RuleTiming.AfterAction })
                hooks.Register(timing, RuleHookScope.Mission, 0, $"observe:{timing}", (_, trigger) => timings.Add(trigger.Timing));
        }

        await using (var app = new TactableApp(storage.DataPath))
        {
            Observe(app);
            using var http = app.CreateClient();
            roomId = await TableSession.Create(http, token);
            await using var player = new TableSession(app, playerId);
            await using var other = new TableSession(app);
            await player.Join(roomId, "守卫", "p1", token);
            await other.Join(roomId, "巡逻队", "p2", token);
            var group = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            var figure = group.Figures[0];
            doorId = Assert.Single(group.Map.Edges, edge => edge.Kind == "door").Id;
            await player.Apply(new { type = "figure.move", figureId = figure.Id, x = 5, y = 4 }, token);
            var placed = await player.Apply(new { type = "token.place", label = "终端", x = 5, y = 4 }, token);
            var terminal = Assert.Single(placed.Tokens, item => item.Label == "终端");
            var active = await player.Apply(new { type = "activation.start", groupId = figure.GroupId, figureId = figure.Id }, token);
            var available = Assert.Single(active.Action.Available, option => option.Type == "interact");
            Assert.Equal(new[] { doorId, terminal.Id }, available.TargetIds);
            var otherView = await other.View(view => view.Seq == active.Seq, token);
            Assert.Empty(Assert.Single(otherView.Action.Available, option => option.Type == "interact").TargetIds!);

            var paused = await player.Apply(new { type = "interact", figureId = figure.Id }, token);
            Assert.Equal(1, paused.Action.ActionsLeft);
            Assert.Empty(timings);
            seq = paused.Seq;
            var choice = Assert.IsType<ChoiceView>(paused.Action.Choice);
            Assert.Equal("interact.choose", choice.Kind);
            choiceId = Assert.IsType<string>(choice.Id);
            Assert.Equal(2, choice.OptionCount);
            Assert.Equal(new ChoiceView(2), (await other.View(view => view.Seq == seq, token)).Action.Choice);
            var rejected = await other.Do(new
            {
                type = "choice.resolve", choiceId, optionId = choice.Options![0].Id, seq, requestId = "other-choice"
            }, token);
            Assert.Equal("这个待选由另一方选择", rejected.Error);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        Observe(restarted);
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(roomId, "守卫", token);
        Assert.Equal(seq, resumed.Seq);
        Assert.Equal(choiceId, resumed.Action.Choice?.Id);
        var request = Assert.Single(resumed.Log, row => row.Seq == seq && row.Text.Contains("请求选择互动"));
        Assert.NotEqual("", request.Summary);
        Assert.Null(request.Prompt);
        Assert.Equal(1, resumed.Action.ActionsLeft);
        var option = Assert.Single(resumed.Action.Choice!.Options!, option => option.Label.StartsWith("打开"));
        var finished = await restored.Apply(new
        {
            type = "choice.resolve", choiceId, optionId = option.Id, seq, requestId = "resume-interaction"
        }, token);
        Assert.Equal(seq, finished.Seq);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(1, finished.Action.ActionsLeft);
        Assert.Equal(new[] { RuleTiming.InteractAfter, RuleTiming.AfterAction }, timings);
        Assert.Equal("", Assert.Single(finished.Log, row => row.Text == request.Text).Summary);
        Assert.Contains(finished.Log, row => row.Seq == seq && row.Text.Contains("打开") && row.Summary != "");
        Assert.True(Assert.Single(finished.Map.Edges, edge => edge.Id == doorId).Open);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Action.Choice);
        Assert.Equal(2, undone.Action.ActionsLeft);
        Assert.False(Assert.Single(undone.Map.Edges, edge => edge.Id == doorId).Open);
        Assert.All(undone.Log.Where(entry => entry.Seq == seq), entry => Assert.True(entry.Undone));
    }

    [Fact]
    public void PrivateCheckMetadataDoesNotChangePublicLogOrOldEntries()
    {
        var room = NewRoom(surge: 1);
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        room.Seats["p1"] = new("甲", actor);
        room.Seats["p2"] = new("乙", other);
        var old = JsonSerializer.Deserialize<LogEntry>(
            """{"seq":1,"text":"记录","undone":false}""", Database.Json)!;
        room.Log.Add(old);
        var figureId = room.Board.Figures[0].Id;
        var target = new { kind = "token", id = room.Board.Tokens[0].Id };
        Apply(room, "interact", new { figureId, target });
        var roll = Assert.Single(room.Board.Rolls);
        room.Board.Rolls[0] = roll with { TargetAudience = StoryVisibility.Only("p1") };
        room.Log.Add(new(2, room.UpdatedAt, "p1", "检定结束", false)
        {
            Kind = "check.result", RollId = roll.Id, Audience = StoryVisibility.Only("p1")
        });
        Assert.Equal(roll.Id, room.View(actor, []).Log.Last().RollId);
        var hidden = Restore(room);
        hidden.Log.Clear();
        hidden.Log.Add(old);
        hidden.Board.Rolls.Clear();
        foreach (var viewer in new[] { other, Guid.NewGuid() })
        {
            var log = room.View(viewer, []).Log;
            Assert.Equal(hidden.View(viewer, []).Log, log);
            Assert.Equal(old, Assert.Single(log));
            Assert.DoesNotContain("kind", JsonSerializer.Serialize(old, Database.Json));
        }
    }

    [Fact]
    public void CheckAccumulatesForOneTargetThenClearsOnSuccess()
    {
        var room = NewRoom(surge: 1);
        var figureId = room.Board.Figures[0].Id;
        var terminalId = room.Board.Tokens[0].Id;
        var request = new { figureId, target = new { kind = "token", id = terminalId } };

        var first = Apply(room, "interact", request);
        Assert.Contains(first.Logs, log => log.Text.Contains("部分成功，保留 1 点"));
        var roll = Assert.Single(room.Board.Rolls);
        var test = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal(1, test.Retained);
        Assert.False(test.Passed);
        Assert.Equal("test", Assert.Single(roll.Dice).Pool);
        Assert.Empty(roll.Seed!);

        var restored = Restore(room);
        var second = Apply(restored, "interact", request);
        Assert.Equal(2, restored.Board.Rolls.Count);
        Assert.Equal(roll.Seed, restored.Board.Rolls[0].Seed);
        Assert.Equal(roll.Dice, restored.Board.Rolls[0].Dice);
        Assert.True(restored.Board.Rolls[1].Test?.Passed);
        var next = restored.Board.Rolls[1];
        Assert.Equal(roll.Label, next.Label);
        Assert.NotEqual(roll.Id, next.Id);
        Assert.Equal(roll.Id, Assert.Single(first.Logs, line => line.Kind == "check.result").RollId);
        Assert.Equal(next.Id, Assert.Single(second.Logs, line => line.Kind == "check.result").RollId);
        Assert.Empty(restored.Board.Interaction.RetainedSuccesses);
        Assert.Contains(second.Logs, log => log.Text.Contains("累计 2/2，成功"));
        var interaction = Assert.Single(second.Logs, log => log.Text.Contains("与 终端 互动"));
        var recorded = RoomService.RecordOperation(restored, "p2", interaction.Text, storyActions: second.Logs);
        var summary = Assert.Single(recorded.Log, line => line.Text.Contains("与 终端 互动"));
        Assert.Equal(terminalId, Assert.Single(summary.Changes!).TokenId);
        Assert.Equal(next.Id, Assert.Single(recorded.Log, line => line.Kind == "check.result").RollId);
    }

    [Fact]
    public void InteractionAfterRunsForTheSelectedTargetOnceTheCheckPasses()
    {
        var room = NewRoom(surge: 1);
        var figure = room.Board.Figures[0];
        var target = room.Board.Tokens[0];
        var unit = Assert.Single(room.Package.Units);
        BoardActions.AddGroup(room.Board, unit, "p2", "备用步兵");
        var bystander = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 2, Y = 1 };
        var effect = new EffectDef("interaction-damage", 1, new("unit", unit.Id), "triggered",
            [RuleTiming.InteractAfter],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"damage","amount":1,"target":{"kind":"self"}}""", Database.Json)!])
        {
            Conditions = new("compare")
            {
                Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "interact.figure" })
            }
        };
        room = room with { Package = room.Package with { Effects = [.. room.Package.Effects!, effect] } };
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var observed = new List<EffectWindow>();
        hooks.Register(RuleTiming.InteractAfter, RuleHookScope.Mission, 0, "test.interact", (context, trigger) =>
            observed.Add(EffectRuntime.ReadWindow(context, trigger)));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var batch = new RuleBatch("互动");
            var context = new RuleBatchContext(room, room.Board, "p2", null, hooks, batch);
            var input = new OperationInput(JsonSerializer.SerializeToElement(new { figureId = figure.Id }, Database.Json));
            new BoardActions(room, room.Board, "p2", input, context).Apply("interact");
            var choice = Assert.IsType<PendingChoice>(batch.Choice);
            context.Drain();
            Assert.Empty(observed);
            context.Resolve(Assert.Single(choice.Options, option => option.Label.StartsWith("检定")).Id);
            context.Drain();
        }

        var window = Assert.Single(observed);
        Assert.Equal(figure.Id, window.FigureId);
        Assert.Equal(figure.Id, window.Values!["interact.figure"].GetString());
        Assert.Equal(target.Id, window.Values!["interact.target"].GetString());
        Assert.Equal(1, room.Board.Figures.Single(item => item.Id == figure.Id).Damage);
        Assert.Equal(0, room.Board.Figures.Single(item => item.Id == bystander.Id).Damage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CheckUsesAndDiscardsFocusFromTheRoll(bool alreadyFocused)
    {
        var room = NewRoom(surge: 1);
        var green = room.Package.Dice[0] with { Id = "green", Name = "绿骰" };
        var actor = room.Board.Figures[0];
        var focus = new EffectDef("focus-check", 1, new("unit", actor.UnitDefId), "triggered", [RuleTiming.TestBeforeRoll],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"applyCondition","conditionId":"focus","target":{"kind":"self"}}""", Database.Json)!]);
        room = room with
        {
            Package = room.Package with
            {
                Dice = [.. room.Package.Dice, green],
                Conditions = [new("focus", "专注", "")],
                Effects = [.. room.Package.Effects!, focus]
            }
        };
        var figure = room.Board.Figures[0] = actor with { Conditions = alreadyFocused ? ["focus"] : [] };
        Apply(room, "interact", new
        {
            figureId = figure.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id }
        });

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal(new[] { "test-die", "green" }, roll.Dice.Select(die => die.DieId));
        Assert.True(roll.Test?.Passed);
        Assert.DoesNotContain("focus", room.Board.Figures[0].Conditions);
    }

    [Fact]
    public void CheckWithNoSuccessPreservesNoProgress()
    {
        var room = NewRoom(surge: 0);
        var result = Apply(room, "interact", new
        {
            figureId = room.Board.Figures[0].Id, target = new { kind = "token", id = room.Board.Tokens[0].Id }
        });
        Assert.Contains(result.Logs, log => log.Text.EndsWith("0/2，失败"));
        Assert.Empty(room.Board.Interaction.RetainedSuccesses);
        Assert.DoesNotContain(result.Logs, log => log.Type == "interact");
    }

    [Fact]
    public void ChoicePersistsAndOnlySelectingSeatSeesTargets()
    {
        var room = NewRoom(surge: 1);
        var snapshot = Restore(room);
        var batch = new RuleBatch("批次");
        Apply(room, "interact", new { figureId = room.Board.Figures[0].Id }, batch);
        var pending = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal(2, pending.Options.Length);
        var other = pending.View("p1");
        Assert.Null(other.Id);
        Assert.Null(other.Options);

        var persistedBatch = Restore(batch);
        var persistedRoom = Restore(room);
        Assert.Equal(pending.Id, persistedBatch.Choice?.Id);
        var resumed = Context(persistedRoom, persistedBatch);
        var door = Assert.Single(pending.Options, option => option.Label.StartsWith("打开"));
        resumed.Resolve(door.Id);

        Assert.Null(persistedBatch.Choice);
        Assert.True(persistedRoom.Board.Map.Edges.Single().Open);
        Assert.False(snapshot.Board.Map.Edges.Single().Open);
    }

    [Fact]
    public void DoorReportsLockAndRangeWithChineseReasons()
    {
        var room = NewRoom(surge: 1);
        var input = new { figureId = room.Board.Figures[0].Id, target = new { kind = "door", id = "v:1,0" } };
        room.Board.DoorObjects["v:1,0"] = new("门实例", null, 0, true);
        Assert.Equal("门已锁，须按剧本效果解锁", Assert.Throws<OperationError>(() => Apply(room, "interact", input)).Message);

        room.Board.DoorObjects["v:1,0"] = new("门实例", null, 0, false);
        room.Board.Figures[0] = room.Board.Figures[0] with { X = 3 };
        Assert.Equal("目标不在互动范围内或当前不能互动",
            Assert.Throws<OperationError>(() => Apply(room, "interact", input)).Message);
        Assert.False(room.Board.Map.Edges.Single().Open);
    }

    [Fact]
    public void SingleDoorOpeningSeatsOverrideTheLock()
    {
        var room = NewRoom(surge: 1);
        var figure = room.Board.Figures[0];
        var door = Assert.Single(room.Board.Map.Edges);
        room.Board.Map.Edges[0] = door with { OpenSeats = ["p2"] };
        room.Board.DoorObjects[door.Id] = new("门实例", null, 0, true);

        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.Contains(door.Id, actions.InteractionTargetIds(figure));
        Assert.Throws<OperationError>(() => Apply(room, "door.toggle", new { edgeId = door.Id }));
        Apply(room, "interact", new { figureId = figure.Id, target = new { kind = "door", id = door.Id } });
        Assert.True(Assert.Single(room.Board.Map.Edges).Open);
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(0, false, false)]
    public void GuardOnTokenBlocksRangeButNotAdjacency(int guardX, bool adjacentOnly, bool allowed)
    {
        var restriction = adjacentOnly
            ? "\"noAdjacent\":{\"seat\":\"p1\"}"
            : "\"noNearby\":{\"distance\":1,\"figure\":{\"seat\":\"p1\"}}";
        var rule = JsonSerializer.Deserialize<StoryInteraction>($$"""
            {"id":"inspect","target":{"kind":"token","ref":"controls"},{{restriction}}}
            """, JsonSerializerOptions.Web)!;
        var room = WithMissionRules(NewRoom(surge: 1), rule);
        var actor = room.Board.Figures[0];
        room.Board.Figures.Add(actor with { Id = "guard", Owner = "p1", X = guardX, Y = 1 });
        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.Equal(allowed, actions.InteractionTargetIds(actor).Contains(room.Board.Tokens[0].Id));
    }

    [Fact]
    public async Task MissionInteractionRequiresAnExistingRegion()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["interactions"] = JsonNode.Parse("""
            [{"id":"inspect","target":{"kind":"region","ref":"missing"}}]
            """);
        using var rejected = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("inspect", await rejected.Content.ReadAsStringAsync());
        script["interactions"]![0]!["target"]!["ref"] = "depot";
        using var accepted = await StoryDataTests.Import(http, package);
        accepted.EnsureSuccessStatusCode();
    }

    [Fact]
    public void TargetReasonChecksThePriceOfAnAdjacentOnlyInteractionBeforeItsDistance()
    {
        var room = WithMissionRules(NewRoom(1), new("clear", new("token", "controls"), null, null, null)
            { RequireAdjacent = true, MovementPointCost = 2, Label = "清理通道" });
        var b = room.Board;
        b.Map = b.Map with { Edges = [] };
        b.Tokens[0] = b.Tokens[0] with { X = 2 };
        var actor = b.Figures[0];
        b.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        TargetReason Ask() => RoomService.ExplainTarget(room, "p2", 1,
            new(actor.Id, "interact", new("token", b.Tokens[0].Id))).Reason!;
        var cost = Ask();
        Assert.Equal(("movement", 0, 2, 2), (cost.Code, cost.Current, cost.Limit, cost.Missing));
        Assert.Equal("清理通道", cost.SourceLabel);
        Assert.Null(cost.Nearest);
        b.ActionState = b.ActionState with { MovementPoints = 2 };
        Assert.Equal("distance", Ask().Code);
    }

    [Theory]
    [InlineData("attack")]
    [InlineData("interact")]
    [InlineData("effect.activate")]
    public void TargetReasonPrivateRegionAndUnknownIdAreByteIdentical(string action)
    {
        var room = WithMissionRules(NewRoom(1), new("search", new("region", "store"), null, null, null));
        var scene = room.Package.Scenarios[0];
        var area = new StoryRegion("store", "仓库", null, [[0, 0]], null) { PrivateName = true, Hidden = true };
        var script = scene.Script! with { Regions = [area] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var b = room.Board;
        b.Story!.RevealedRegions.Add(area.Id);
        var actor = b.Figures[0];
        b.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        TargetReasonView Ask(string id) => RoomService.ExplainTarget(room, "p2", 1, new(actor.Id, action, new("region", id)));
        var answer = Ask(area.Id);
        Assert.Equal("unavailable", answer.Reason!.Code);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(Ask("missing"), Database.Json),
            JsonSerializer.SerializeToUtf8Bytes(answer, Database.Json));
    }

    [Fact]
    public void TargetReasonReservesTheInteractionCostAfterWalking()
    {
        var room = WithMissionRules(NewRoom(1), new("inspect", new("token", "controls"), null, null, null)
            { MovementPointCost = 2, Label = "检查终端" });
        var b = room.Board;
        var actor = b.Figures[0];
        b.Map = b.Map with { Edges = [] };
        b.Tokens[0] = b.Tokens[0] with { X = 3 };
        b.Activation = new(actor.GroupId, "p2", actor.Id, 1, []);
        var request = new TargetReasonRequest(actor.Id, "interact", new("token", b.Tokens[0].Id));
        TargetReason Ask() => RoomService.ExplainTarget(room, "p2", 1, request).Reason!;
        Assert.Equal("movement", Ask().Code);
        b.ActionState = b.ActionState with { MovementPoints = 2 };
        var reason = Ask();
        Assert.Equal("distance", reason.Code);
        Assert.Equal("检查终端", reason.SourceLabel);
        Assert.True(reason.Nearest!.UsesMoveAction);
        Assert.Equal(2, reason.Nearest.Cost);
        b.Activation = b.Activation with { ActionsLeft = 0 };
        Assert.Null(Ask().Nearest);
        b.Tokens[0] = b.Tokens[0] with { FaceUp = false };
        Assert.Null(Ask().SourceLabel);
    }

    [Fact]
    public void TargetReasonDistinguishesCheckUsesAndPublicCosts()
    {
        var room = WithMissionRules(NewRoom(1), new("inspect", new("token", "controls"), null, null,
            new(["strength"], 1)) { Label = "检查终端" });
        var b = room.Board;
        var actor = b.Figures[0];
        b.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "turn" };
        var request = new TargetReasonRequest(actor.Id, "interact", new("token", b.Tokens[0].Id));
        TargetReason? Ask() => RoomService.ExplainTarget(room, "p2", 1, request).Reason;
        Assert.Equal("check", Ask()!.Code);
        Assert.Equal("strength", Ask()!.Attribute);
        room = WithMissionRules(room, new("inspect", new("token", "controls"), null, null, null)
            { MovementPointCost = 2, Label = "检查终端", OncePerActivation = true });
        b = room.Board;
        b.ActionState = b.ActionState with { MovementPoints = 1 };
        var cost = Ask()!;
        Assert.Equal("movement", cost.Code);
        Assert.Equal("检查终端", cost.SourceLabel);
        Assert.Equal(1, cost.Missing);
        b.ActionState = b.ActionState with { MovementPoints = 2 };
        Assert.Null(Ask());
        b.Interaction.ActivationUses[$"{actor.Id.Length}:{actor.Id}{MissionInteractions.ProgressId("inspect")}"] = "turn";
        Assert.Equal("used", Ask()!.Code);
    }

    [Fact]
    public void OnlyTheActorInsideAVisibleRegionSeesItsMissingPoints()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("leave", new("region", "work"), null, null, null) { MovementPointCost = 2 });
        var scene = room.Package.Scenarios[0];
        var area = new StoryRegion("work", "Workshop", "工区", [[0, 0]], null) { Hidden = true };
        var script = scene.Script! with { Regions = [area] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var board = room.Board;
        board.Tokens.Clear();
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 0, []);
        board.ActionState = new() { BaseActions = 2, ActionsSpent = true, MovementPoints = 1 };

        var hidden = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        Assert.Null(hidden.RegionShortfalls);
        var request = new TargetReasonRequest(actor.Id, "interact", new("region", area.Id));
        Assert.Equal("unavailable", RoomService.ExplainTarget(room, "p2", 1, request).Reason!.Code);
        board.Story!.RevealedRegions.Add(area.Id);
        var blocked = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        Assert.False(blocked.Enabled);
        Assert.Empty(blocked.TargetIds!);
        Assert.Null(blocked.TargetRegions);
        Assert.Equal(new RegionShortfall("work", "工区", 2, 1), Assert.Single(blocked.RegionShortfalls!));
        foreach (var seat in new string?[] { "p1", null })
            Assert.All(ActionProjection.Create(room, seat).Available, item => Assert.Null(item.RegionShortfalls));
        Assert.Throws<OperationError>(() => Apply(room, "interact",
            new { type = "interact", figureId = actor.Id, target = new { kind = "region", id = area.Id } }));

        board.Figures[0] = actor with { Y = 1 };
        Assert.Null(Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact").RegionShortfalls);
        board.Figures[0] = actor;
        board.ActionState = board.ActionState with { MovementPoints = 2 };
        var ready = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        Assert.True(ready.Enabled);
        Assert.Equal(area.Id, Assert.Single(ready.TargetRegions!).Id);
        Assert.Equal(2, ready.TargetRegions![0].MovementPointCost);
        Assert.Equal("互动：工区", ready.TargetRegions[0].ActionLabel);
        foreach (var seat in new string?[] { "p1", null })
            Assert.All(ActionProjection.Create(room, seat).Available, item => Assert.Null(item.TargetRegions));
        Assert.Null(ready.RegionShortfalls);
    }

    [Fact]
    public void RegionInteractionUsesVisibleCellsAndKeepsProgressAcrossStagesAndActors()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("region", "work"), null, null, new(["skill"], 2)));
        var scene = room.Package.Scenarios[0];
        var area = new StoryRegion("work", "Workshop", "工区", [[3, 1], [0, 1]], null) { Hidden = true };
        var next = new StoryMapStage("next", room.Package.Maps[0] with { Id = "next" },
            [area with { Cells = [[3, 1]], Hidden = false }], null);
        var script = scene.Script! with { Regions = [area], MapStages = [next] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var actor = room.Board.Figures[0];
        var actions = new BoardActions(room, room.Board, "p2", default);
        var target = new { kind = "region", id = area.Id };
        var request = new { figureId = actor.Id, target };
        Assert.DoesNotContain(area.Id, actions.InteractionTargetIds(actor));
        Assert.Throws<OperationError>(() => Apply(room, "interact", request));
        Assert.Empty(room.Board.Rolls);
        room.Board.Story!.RevealedRegions.Add(area.Id);
        Assert.Contains(area.Id, actions.InteractionTargetIds(actor, out var regions));
        var visible = Assert.Single(regions!);
        Assert.Equal(area.Id, visible.Id);
        Assert.Equal(new Cell[] { new(3, 1), new(0, 1) }, visible.Cells);
        var batch = new RuleBatch("选择目标");
        Apply(room, "interact", new { figureId = actor.Id }, batch);
        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Contains("工区", Assert.Single(choice.Options, option => option.Region?.Id == area.Id).Label);
        Assert.Null(choice.View("p1").Options);

        Apply(room, "interact", request);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal(1, roll.Test!.Retained);
        Assert.Equal("工区", roll.TargetLabel);
        Assert.True(StoryVisibility.CanSeeRoll(room.Board, roll, "p2"));
        Assert.True(StoryVisibility.CanSeeRoll(room.Board, roll, "p1"));
        Assert.False(StoryVisibility.CanSeeRoll(room.Board, roll, null));
        room = Restore(room);
        room.Board.Story!.MapStageId = next.Id;
        Assert.Equal("工区", Assert.Single(room.Board.Rolls).TargetLabel);
        Assert.Throws<OperationError>(() => Apply(room, "interact", request));
        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p2", "维修员");
        var other = room.Board.Figures[^1] with { X = 3, Y = 1 };
        room.Board.Figures[^1] = other;
        Apply(room, "interact", new { figureId = other.Id, target });
        Assert.Equal(2, room.Board.Rolls.Count);
        Assert.Equal(1, room.Board.Rolls.Last().Test!.PriorRetained);
        Assert.True(room.Board.Rolls.Last().Test!.Passed);
        Assert.Empty(room.Board.Interaction.RetainedSuccesses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FreeDoorCheckSharesOneAttemptAcrossDoors(int successes)
    {
        var target = JsonSerializer.Deserialize<StoryInteractionTarget>(
            """{"kind":"door","refs":["v:1,0","h:0,1"]}""", Database.Json)!;
        var room = WithMissionRules(NewRoom(successes), new("unlock", target, null, null,
            new(["skill"], 1) { OncePerActivation = true }) { MovementPointCost = 0 });
        var board = room.Board;
        board.Map = board.Map with { Edges = [.. board.Map.Edges, new("h:0,1", "door", false)] };
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "first" };
        board.ActionState = new() { BaseActions = 2 };
        string[] Targets() => [.. new BoardActions(room, board, "p2", default).InteractionTargetIds(actor)];

        Assert.Contains("h:0,1", Targets());
        InteractInStory(room, new { figureId = actor.Id, target = new { kind = "door", id = "v:1,0" } });
        Assert.Equal(2, board.Activation!.ActionsLeft);
        Assert.Single(board.Rolls);
        Assert.Equal(successes == 1, board.Map.Edges[0].Open);
        Assert.DoesNotContain("h:0,1", Targets());
        board.Activation = board.Activation with { Id = "second" };
        Assert.Contains("h:0,1", Targets());
    }

    [Fact]
    public void MissionRewardReadsOnlySuccessesStillOnTheToken()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("work", new("token", "controls"), null, null, new(["skill"], 2)));
        var request = new
        {
            figureId = room.Board.Figures[0].Id,
            target = new { kind = "token", id = room.Board.Tokens[0].Id }
        };
        var condition = new StoryCondition("retainedSuccesses")
        {
            Id = "work", Target = new("token", "controls", null),
            Op = "gte", Value = JsonSerializer.SerializeToElement(1)
        };
        bool HasProgress() => StoryEngine.MatchesBoard(room, room.Board, condition);

        Assert.False(HasProgress());
        Apply(room, "interact", request);
        room = Restore(room);
        Assert.True(HasProgress());
        Apply(room, "interact", request);
        Assert.False(HasProgress());
    }

    [Fact]
    public void MissionDoorRetainsSuccessesForNextAttempt()
    {
        const string doorId = "v:1,0";
        var room = WithMissionRules(NewRoom(surge: 1),
            new("unlock", new("door", doorId), new("p2", null, "soldier", null, null), null, new(["skill"], 2)));
        room.Board.DoorObjects[doorId] = new("门实例", null, 0, true);
        var figure = room.Board.Figures[0];
        var request = new { figureId = figure.Id, target = new { kind = "door", id = doorId } };

        Apply(room, "interact", request);
        Assert.False(Assert.Single(room.Board.Map.Edges).Open);
        Assert.Equal(1, Assert.Single(room.Board.Rolls).Test?.Retained);

        room = Restore(room);
        Apply(room, "interact", request);
        Assert.True(Assert.Single(room.Board.Map.Edges).Open);
        Assert.Empty(room.Board.Interaction.RetainedSuccesses);
    }

    [Theory]
    [InlineData(false, "摧毁终端（力量检定）", "摧毁终端（技术检定）")]
    [InlineData(true, "摧毁终端（力量 + 技术检定）")]
    public void TokenCheckChoicesShowAttributeDisplayNames(bool combine, params string[] expected)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["strength", "tech"], 2) { CombineAttributes = combine })
            {
                Label = "摧毁终端"
            });
        var unit = room.Package.Units[0] with { Attributes = new() { ["strength"] = ["test-die"], ["tech"] = ["test-die"] } };
        room = room with { Package = room.Package with { Units = [unit] } };

        var batch = new RuleBatch("互动");
        Apply(room, "interact", new { figureId = room.Board.Figures[0].Id }, batch);

        var labels = batch.Choice!.Options.Select(option => option.Label).ToArray();
        Assert.Equal(expected, labels.Where(label => label.StartsWith("摧毁终端")));
    }

    [Fact]
    public void EffectCheckWithoutTextShowsAttributeDisplayName()
    {
        var room = NewRoom(surge: 1);
        var unit = room.Package.Units[0] with { Attributes = new() { ["insight"] = ["test-die"] } };
        var check = room.Package.Effects![0] with
        {
            Operations = [new("test") { Arguments = new()
            {
                ["attribute"] = JsonSerializer.SerializeToElement("insight"),
                ["difficulty"] = JsonSerializer.SerializeToElement(2)
            } }]
        };
        room = room with { Package = room.Package with { Units = [unit], Effects = [check] } };

        var batch = new RuleBatch("互动");
        Apply(room, "interact", new { figureId = room.Board.Figures[0].Id }, batch);

        Assert.Contains(batch.Choice!.Options, option => option.Label == "检定：洞察（终端）");
    }

    [Fact]
    public void CombinedCheckRollsBothCurrentPoolsAndAddsFocusOnce()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill", "power"], 4)
            {
                CombineAttributes = true
            }));
        var die = room.Package.Dice[0];
        var green = die with { Id = "green" };
        var power = die with { Id = "power-die", Faces = [die.Faces[0] with { Surge = 2 }] };
        var unit = room.Package.Units[0] with
        {
            Wounded = new(null, null, null, null, null,
                new() { ["skill"] = [die.Id], ["power"] = [power.Id] }, null, null, null)
        };
        room = room with
        {
            Package = room.Package with { Units = [unit], Dice = [die, power, green], Conditions = [new("focus", "专注", "")] }
        };
        var figure = room.Board.Figures[0];
        var target = new { kind = "token", id = room.Board.Tokens[0].Id };
        Assert.DoesNotContain(target.id, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(figure));
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));

        room.Board.Figures[0] = figure with { Flags = new() { ["wounded"] = true }, Conditions = ["focus"] };
        InteractInStory(room, new { figureId = figure.Id, target });

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal("skill + power", roll.Label);
        Assert.Equal(new[] { die.Id, power.Id, green.Id }, roll.Dice.Select(item => item.DieId));
        var check = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal((4, 4, true), (check.Rolled, check.Total, check.Passed));
        Assert.DoesNotContain("focus", room.Board.Figures[0].Conditions);
    }

    [Fact]
    public void CombinedCheckAppliesOneFixedResultWhenADicePoolIsMissing()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill", "power"], 2)
            {
                CombineAttributes = true
            }));
        var unit = room.Package.Units[0] with { FixedAttributeSuccesses = 1 };
        room = room with { Package = room.Package with { Units = [unit] } };

        InteractInStory(room, new
        {
            figureId = room.Board.Figures[0].Id, target = new { kind = "token", id = room.Board.Tokens[0].Id }
        });

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Empty(roll.Dice);
        var check = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal(1, check.AutomaticSuccesses);
        Assert.Equal((1, 1, false), (check.Total, check.Retained, check.Passed));
    }

    [Theory]
    [InlineData(2, 4, 0, true)]
    [InlineData(-1, 1, 1, false)]
    [InlineData(-4, 0, 0, false)]
    public void TestWindowsRerollAndUseOnlyTheTestersSuccessModifier(int delta, int total, int retained, bool passed)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 4)));
        var tester = room.Board.Figures[0];
        room.Board.Figures.Add(tester with { Id = "其他棋子", X = 1 });
        var request = new { figureId = tester.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id } };
        Apply(room, "interact", request);
        Assert.Equal(1, Assert.Single(room.Board.Rolls).Test!.Retained);

        var reroll = new EffectDef("test-roll-effect", 1,
            new("unit", room.Package.Units[0].Id), "passive", [RuleTiming.TestRoll],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"rerollDie","pool":"test","count":1}""", Database.Json)!]);
        var modify = new EffectDef("test-resolve-effect", 1,
            new("unit", room.Package.Units[0].Id), "passive", [RuleTiming.TestResolve],
            [JsonSerializer.Deserialize<EffectOp>($$"""{"type":"modifyRoll","roll":"current","field":"successes","delta":{{delta}}}""", Database.Json)!]);
        room = room with { Package = room.Package with { Effects = [reroll, modify] } };

        var context = Apply(room, "interact", request);

        var roll = Restore(room).Board.Rolls[^1];
        Assert.True(Assert.Single(roll.Dice).Rerolled);
        var result = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal((1, 1, delta, total, retained, passed),
            (result.Rolled, result.PriorRetained, result.SuccessModifier, result.Total, result.Retained, result.Passed));
        var log = Assert.Single(context.Logs, entry => entry.Text.Contains("成功数"));
        Assert.Contains("本次检定的成功数", log.Text);
        Assert.Equal(retained, room.Board.Interaction.RetainedSuccesses.GetValueOrDefault(room.Board.Tokens[0].Id)
            ?.Values.Sum() ?? 0);
    }

    [Theory]
    [InlineData(1, 1, 0, 0.5, 0.5)]
    [InlineData(2, 2, 0, 0.25, 1.0)]
    [InlineData(2, 2, 1, 0.75, 2.0)]
    public void PreviewCountsEveryFaceAndPriorSuccess(int dice, int required, int prior, double pass, double mean)
    {
        DieFace[] faces = [new(0, 0, 0, 0, 0, 0, null), new(0, 1, 0, 0, 0, 0, null)];
        var odds = CheckOdds.Calculate(Enumerable.Repeat(faces, dice),
            new("inspect", required, 0, 0, 0, false) { PriorRetained = prior });
        Assert.Equal(pass, odds.Pass);
        Assert.Equal(mean, odds.SuccessMean);
        Assert.Equal(1, odds.Successes.Sum(item => item.P));
        Assert.Equal(prior, odds.Successes[0].Value);
    }

    [Fact]
    public void InteractionPreviewUsesTheSelectableOptionIds()
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("inspect", new("token", "controls"), null, null, null));
        var scene = Assert.Single(room.Package.Scenarios);
        var script = scene.Script! with { Interactions = [.. scene.Script!.Interactions!,
            new("operate", new("token", "controls"), null, null, null)] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var actor = room.Board.Figures[0];
        var marker = Assert.Single(room.Board.Tokens);
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        var payload = new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = marker.Id } };
        var preview = Preview(room, payload);
        var batch = new RuleBatch("inspect");
        Apply(room, "interact", payload, batch);
        Assert.Equal(2, preview.Options.Length);
        Assert.Equal(batch.Choice!.Options.Select(o => (o.Id, o.Label)),
            preview.Options.Select(o => (o.OptionId!, o.Label)));
        Assert.All(batch.Choice.Options, o => Assert.Equal(new Cell(marker.X, marker.Y), o.Cell));
        Assert.All(batch.Choice.Options, o => Assert.Equal(marker.Id, o.TokenId));
    }

    private static InteractionPreview Preview(RoomState room, object payload)
    {
        var input = new OperationInput(JsonSerializer.SerializeToElement(payload, Database.Json));
        RuleBatchContext Copy(RuleBatch batch)
        {
            var hooks = new RuleHooks();
            BoardActions.RegisterInteractionHooks(hooks);
            return new(room, Restore(room.Board), "p2", null, hooks, batch, preview: true);
        }
        var rules = Copy(new("查询"));
        return new BoardActions(room, rules.Board, "p2", input, rules).PreviewInteraction(1, Copy);
    }

    [Fact]
    public void TestBeforeRollAddsDiceToAnInteractionPool()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 1)));
        var extraDie = room.Package.Dice[0].Id;
        var effect = new EffectDef("add-test-die", 1, new("unit", room.Package.Units[0].Id), "passive",
            [RuleTiming.TestBeforeRoll],
            [JsonSerializer.Deserialize<EffectOp>(
                $$"""{"type":"addDie","pool":"test","die":"{{extraDie}}","count":1}""", Database.Json)!]);
        room = room with { Package = room.Package with { Effects = [effect] } };

        var figure = room.Board.Figures[0];
        room.Board.Activation = new(figure.GroupId, "p2", figure.Id, 2, []);
        var payload = new { figureId = figure.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id } };
        var preview = Preview(room, payload);
        var check = Assert.IsType<CheckPreview>(Assert.Single(preview.Options).Check);
        var action = Assert.Single(preview.Options);
        Assert.NotNull(action.ActionLabel);
        Assert.StartsWith(action.ActionLabel + "（", action.Label);
        Assert.NotNull(check.Dice[1].Source);
        Assert.Empty(room.Board.Rolls);
        Apply(room, "interact", payload);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal(roll.Dice.Select(die => die.DieId), check.Dice.Select(die => die.DieId));
        Assert.Equal(roll.Test!.Required, check.Required);
        Assert.Equal(roll.Test.PriorRetained, check.PriorRetained);
        Assert.Equal(2, roll.Dice.Length);
        Assert.All(roll.Dice, die => Assert.Equal("test", die.Pool));
    }

    [Theory]
    [InlineData(2, 1, true, 1)]
    [InlineData(2, 0, true, 0)]
    [InlineData(1, 1, true, 0)]
    [InlineData(1, 0, false, 0)]
    public void InteractBeforeResumesTheSameDoorAfterTesting(int successes, int actions, bool opens, int remaining)
    {
        var room = NewRoom(successes);
        var board = room.Board;
        var figure = board.Figures[0];
        board.Activation = new(figure.GroupId, "p2", figure.Id, actions, []) { Id = "activation" };
        board.ActionState = new() { BaseActions = 2, ActionsSpent = actions == 0 };
        var zone = new ZoneState("gear", "p2", "play", "装备", "all", [new("tool-instance", "tool", true, false)]);
        board.Zones.Add(zone);
        var effect = new EffectDef("lever-assist", 1, new("card", "tool"), "activated", [RuleTiming.InteractBefore],
            JsonSerializer.Deserialize<EffectOp[]>("""
                [{"type":"exhaust","card":"source.card"},
                 {"type":"test","target":{"kind":"context","selector":"interact.figure"},"attribute":"skill",
                  "difficulty":2,"onSuccess":[{"type":"waiveInteractionAction"}]}]
                """, Database.Json)!);
        room = room with { Package = room.Package with { Effects = [effect] } };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        var option = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        var doorId = board.Map.Edges[0].Id;
        Assert.Contains(doorId, option.TargetIds!);

        var batch = new RuleBatch("互动批次");
        var context = Apply(room, "interact", new { type = "interact", figureId = figure.Id, target = new { kind = "door", id = doorId } }, batch);
        context.Drain();
        Assert.Equal("p2", Assert.IsType<PendingChoice>(batch.Choice).Seat);
        Assert.False(board.Map.Edges[0].Open);
        Assert.Equal(actions, board.Activation!.ActionsLeft);

        room = Restore(room);
        context = Context(room, Restore(batch));
        context.Resolve("activate");
        context.Drain();
        board = room.Board;
        Assert.Equal(opens, board.Map.Edges[0].Open);
        Assert.Equal(remaining, board.Activation!.ActionsLeft);
        Assert.True(Assert.Single(board.Zones.Single(item => item.Id == zone.Id).Cards).Exhausted);
        Assert.Equal(successes >= 2, Assert.Single(board.Rolls).Test!.Passed);
        if (actions > remaining)
            Assert.Equal(doorId, Assert.Single(board.Effects.ActionHistory).TargetId);
        else
            Assert.Empty(board.Effects.ActionHistory);
        if (actions == 0)
            Assert.False(Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact").Enabled);
    }

    [Fact]
    public void InteractBeforeSuppressesVictoryForBothSeatsUntilTheResponseIsSpent()
    {
        var room = WithMissionRules(NewRoom(2), new("send", new("token", "controls"), null, null, null));
        var board = room.Board;
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "activation" };
        board.ActionState = new() { BaseActions = 2 };
        board.Zones.Add(new("gear", "p2", "play", "装备", "all", [new("tool-instance", "tool", true, false)]));
        var effect = new EffectDef("lever-assist", 1, new("card", "tool"), "activated", [RuleTiming.InteractBefore],
            JsonSerializer.Deserialize<EffectOp[]>("""
                [{"type":"exhaust","card":"source.card"},
                 {"type":"test","target":{"kind":"context","selector":"interact.figure"},"attribute":"skill",
                  "difficulty":2,"onSuccess":[{"type":"waiveInteractionAction"}]}]
                """, Database.Json)!) { Name = "隐蔽工具" };
        var scene = Assert.Single(room.Package.Scenarios);
        var goal = new Objective("send", "p2", "all", "送出信号", null);
        board.Story!.Objectives.Add(goal);
        var script = scene.Script! with
        {
            Objectives = [goal],
            Results = [new("sent", new("token") { State = "interacted", Refs = ["controls"] },
                null, "p2", new("完成", null), null)]
        };
        room = room with { Package = room.Package with { Effects = [effect], Scenarios = [scene with { Script = script }] } };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        Verify(false);

        // 在另一处实际用掉装备。这次响应结束后，目标互动才可以直接完成。
        var batch = new RuleBatch("开门");
        Apply(room, "interact", new { type = "interact", figureId = actor.Id,
            target = new { kind = "door", id = board.Map.Edges[0].Id } }, batch).Drain();
        Assert.Equal("p2", Assert.IsType<PendingChoice>(batch.Choice).Seat);
        var context = Context(room, batch);
        context.Resolve("activate");
        context.Drain();
        Assert.True(Assert.Single(board.Zones.Single(z => z.Id == "gear").Cards).Exhausted);
        Verify(true);

        // 旧房间中若声明了无法由本次事件证明的结局，只认目标关联。
        board.Story.Objectives[0] = goal with { Finishes = [new("send") { Damage = 5 }] };
        Verify(false);

        void Verify(bool wins)
        {
            foreach (var seat in new[] { "p2", "p1" })
            {
                var action = ActionProjection.Create(room, seat);
                var hint = Assert.Single(action.ObjectiveInteractions!);
                Assert.True(hint.Enabled);
                Assert.Empty(hint.Shortfalls);
                Assert.DoesNotContain("隐蔽工具", System.Text.RegularExpressions.Regex.Unescape(JsonSerializer.Serialize(hint)));
                Assert.Equal(wins, hint.Wins);
                var button = Assert.Single(action.Available, a => a.Type == "interact");
                Assert.Equal(seat == "p2", button.Objective);
                Assert.Equal(seat == "p2" && wins, button.Wins);
            }
        }
    }

    // 对方在互动前作完选择，互动仍由原来那一方继续，花的是原来那一方的行动。
    [Fact]
    public void InteractBeforeContinuesForTheActingSeatAfterTheOpponentChooses()
    {
        var room = NewRoom(2);
        var board = room.Board;
        var figure = board.Figures[0];
        board.Activation = new(figure.GroupId, "p2", figure.Id, 1, []) { Id = "activation" };
        board.Zones.Add(new("gear", "p2", "play", "装备", "all", [new("tool-instance", "tool", true, false)]));
        var effect = new EffectDef("alarm", 1, new("card", "tool"), "triggered", [RuleTiming.InteractBefore],
            JsonSerializer.Deserialize<EffectOp[]>("""
                [{"type":"choose","choiceId":"alarm","chooseSeat":"p1","required":true,"prompt":"选择警报",
                  "source":[{"id":"loud","label":"响亮"},{"id":"quiet","label":"安静"}]}]
                """, Database.Json)!);
        room = room with { Package = room.Package with { Effects = [effect] } };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        var doorId = board.Map.Edges[0].Id;

        var batch = new RuleBatch("互动批次");
        Apply(room, "interact", new { type = "interact", figureId = figure.Id, target = new { kind = "door", id = doorId } }, batch).Drain();
        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p1", choice.Seat);
        Assert.False(board.Map.Edges[0].Open);

        room = Restore(room);
        var context = Context(room, Restore(batch), seat: "p1");
        context.Resolve(choice.Options!.Single(option => option.Label == "安静").Id);
        context.Drain();
        Assert.True(room.Board.Map.Edges[0].Open);
        Assert.Equal(0, room.Board.Activation!.ActionsLeft);
    }

    [Fact]
    public void TestBeforeRollReplacesAnInteractionAttributeBeforeAddingDice()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 2)));
        var figure = room.Board.Figures[0];
        var unit = room.Package.Units[0];
        unit.Attributes!["strength"] = ["strength-die"];
        var strengthDie = room.Package.Dice[0] with { Id = "strength-die", Faces = [new(0, 1, 0, 0, 0, 0, null)] };
        var source = new EffectSource("unit", unit.Id);
        var replace = new EffectDef("test-by-strength", 1, source, "activated", [RuleTiming.TestBeforeRoll],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"replaceTestAttribute","attribute":"strength"}""", Database.Json)!])
        {
            Conditions = new("compare") { Ref = "test.attribute", Operator = "eq", Value = JsonSerializer.SerializeToElement("skill") }
        };
        var add = new EffectDef("test-extra-die", 1, source, "passive", [RuleTiming.TestBeforeRoll],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"addDie","pool":"test","die":"strength-die","count":1}""", Database.Json)!]);
        room = room with { Package = room.Package with { Dice = [.. room.Package.Dice, strengthDie], Effects = [replace, add] } };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        var batch = new RuleBatch("检定批次");
        Apply(room, "interact", new { figureId = figure.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id } }, batch);
        Assert.NotNull(batch.Choice);
        room = Restore(room);
        var context = Context(room, Restore(batch));
        context.Resolve("activate");
        context.Drain();

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal("strength", roll.Label);
        Assert.Equal(new[] { "strength-die", "strength-die" }, roll.Dice.Select(die => die.DieId));
        Assert.True(roll.Test!.Passed);
    }

    [Fact]
    public void TestResponseWithoutHintUsesTheEffectName()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 1)));
        var response = new EffectDef("test-response", 1, new("unit", room.Package.Units[0].Id), "activated", [RuleTiming.TestResolve],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"modifyRoll","roll":"current","field":"successes","delta":1}""", Database.Json)!])
            { NameZh = "集中注意" };
        room = room with { Package = room.Package with { Effects = [response] } };
        var batch = new RuleBatch("检定批次");
        Apply(room, "interact", new
        {
            figureId = room.Board.Figures[0].Id,
            target = new { kind = "token", id = room.Board.Tokens[0].Id }
        }, batch);

        Assert.Equal("集中注意", batch.Choice!.Prompt);
        batch = Restore(batch);
        var resumed = Context(room, batch);
        resumed.Resolve("activate");
        resumed.Drain();
        Assert.True(Assert.Single(room.Board.Rolls).Test!.Passed);
    }

    [Fact]
    public void NearbyAllyCanRespondToTest()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 1)));
        var tester = room.Board.Figures[0];
        var supporter = room.Package.Units[0] with { Id = "supporter", NameZh = "支援兵" };
        var effect = new EffectDef("nearby-test-response", 1, new("unit", supporter.Id), "activated",
            [RuleTiming.TestResolve],
            [JsonSerializer.Deserialize<EffectOp>("""{"type":"modifyRoll","roll":"current","field":"successes","delta":1}""", Database.Json)!])
        {
            NameZh = "鼓舞",
            Source = new("unit", supporter.Id)
            {
                TestScope = new("range") { Relation = "ally", ObjectKind = "figure", Range = 1 }
            }
        };
        BoardActions.AddGroup(room.Board, supporter, "p2", "支援组");
        room.Board.Figures[^1] = room.Board.Figures[^1] with { X = tester.X, Y = tester.Y + 1 };
        room = room with { Package = room.Package with { Units = [.. room.Package.Units, supporter], Effects = [effect] } };
        var context = Context(room, new RuleBatch("检定批次"));
        var window = new EffectWindow(Seat: "p2", FigureId: tester.Id, AttackId: "检定记录");
        var trigger = new RuleTrigger(RuleTiming.TestResolve, "检定记录",
            JsonSerializer.SerializeToElement(window, Database.Json));
        var discovered = EffectRuntime.Discover(context, trigger, offerActivated: true).ToArray();
        Assert.Contains(discovered, source => source.FigureId == room.Board.Figures[^1].Id);
    }

    [Theory]
    [InlineData(false, "interaction", "inspect")]
    [InlineData(true, "effect", "skill-check")]
    public void TestWindowExposesItsSource(bool effectTest, string kind, string source)
    {
        var room = NewRoom(surge: 0);
        var tester = room.Board.Figures[0];
        var data = effectTest
            ? JsonSerializer.SerializeToElement(new
            {
                seat = tester.Owner,
                figureId = tester.Id,
                rollId = "test-roll",
                seed = "seed",
                effect = new { source = new { definition = new { id = source } } }
            }, Database.Json)
            : JsonSerializer.SerializeToElement(new
            {
                seat = tester.Owner,
                figureId = tester.Id,
                rollId = "test-roll",
                candidate = new { rule = new { id = source } }
            }, Database.Json);
        var context = Context(room, new RuleBatch("检定批次"));
        var trigger = new RuleTrigger(RuleTiming.TestResolve, "test-roll", data);

        var window = EffectRuntime.ReadWindow(context, trigger);

        Assert.Equal(kind, EffectRuntime.Text(window.Values!["test.kind"]));
        Assert.Equal(source, EffectRuntime.Text(window.Values["test.source"]));
    }

    [Fact]
    public void NearbyAllyCanAddTestDieBeforeRolling()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 1)));
        var tester = room.Board.Figures[0];
        var supporter = room.Package.Units[0] with { Id = "supporter", NameZh = "支援兵" };
        var extraDie = room.Package.Dice[0].Id;
        var response = new EffectDef("nearby-test-die", 1, new("unit", supporter.Id), "activated",
            [RuleTiming.TestBeforeRoll],
            [JsonSerializer.Deserialize<EffectOp>(
                $$"""{"type":"addDie","pool":"test","die":"{{extraDie}}","count":1}""", Database.Json)!])
        {
            NameZh = "鼓舞",
            Source = new("unit", supporter.Id)
            {
                TestScope = new("range") { Relation = "ally", ObjectKind = "figure", Range = 1 }
            }
        };
        BoardActions.AddGroup(room.Board, supporter, "p2", "支援组");
        room.Board.Figures[^1] = room.Board.Figures[^1] with { X = tester.X, Y = tester.Y + 1 };
        room = room with { Package = room.Package with { Units = [.. room.Package.Units, supporter], Effects = [response] } };
        var batch = new RuleBatch("检定批次");
        Apply(room, "interact", new
        {
            figureId = tester.Id,
            target = new { kind = "token", id = room.Board.Tokens[0].Id }
        }, batch);

        Assert.Equal("鼓舞", batch.Choice!.Prompt);
        batch = Restore(batch);
        var resumed = Context(room, batch);
        resumed.Resolve("activate");
        resumed.Drain();

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal(2, roll.Dice.Length);
        Assert.All(roll.Dice, die => Assert.Equal("test", die.Pool));
    }

    [Fact]
    public void InteractionTestCanSufferStrainAndRerollMultipleDiceOnceEach()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null,
                new(["skill"], 2) { StrainReroll = 1 }));
        var board = room.Board;
        var figure = board.Figures[0];
        board.Story!.HeroGroups.Add(figure.GroupId);
        var unit = room.Package.Units[0] with
        {
            Attributes = new() { ["skill"] = ["test-die", "test-die"] }
        };
        room = room with { Package = room.Package with { Units = [unit] } };

        var batch = new RuleBatch("检定批次");
        Apply(room, "interact", new
        {
            figureId = figure.Id,
            target = new { kind = "token", id = board.Tokens[0].Id }
        }, batch);
        Assert.Equal("interact.checkStrainReroll", batch.Choice!.Kind);
        var initialRoll = Assert.Single(board.Rolls);
        var waiting = ActionProjection.Create(room with { PendingBatch = batch }, "p1").Choice!;
        Assert.Equal(initialRoll.Id, waiting.RollId);
        Assert.Equal("决定要不要重掷", waiting.WaitText);
        Assert.Null(ActionProjection.Create(room with { PendingBatch = batch }, "p2").Choice!.WaitText);
        Assert.False(initialRoll.Applied);
        Assert.Null(initialRoll.Seed);
        Assert.Empty(board.Interaction.RetainedSuccesses);

        batch = Restore(batch);
        Context(room, batch).Resolve("pay");
        Assert.Equal(1, board.Figures[0].Strain);
        Assert.Equal("interact.checkRerollDie", batch.Choice!.Kind);
        batch = Restore(batch);
        Context(room, batch).Resolve("0");
        Assert.Equal("interact.checkRerollDie", batch.Choice!.Kind);
        Assert.DoesNotContain(batch.Choice.Options, option => option.Id == "0");
        batch = Restore(batch);
        Context(room, batch).Resolve("1");
        Assert.Equal("interact.checkRerollDie", batch.Choice!.Kind);
        batch = Restore(batch);
        Context(room, batch).Resolve("finish");

        var roll = Assert.Single(board.Rolls);
        Assert.All(roll.Dice, die => Assert.True(die.Rerolled));
        Assert.True(roll.Applied);
        Assert.NotNull(roll.Seed);
        Assert.True(roll.Test!.Passed);
        Assert.Equal(1, board.Figures[0].Strain);
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
    }

    [Fact]
    public void InteractionTestCompletesAfterOnePaidReroll()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null,
                new(["skill"], 2) { StrainReroll = 1, StrainRerollLimit = 1 }));
        var board = room.Board;
        var figure = board.Figures[0];
        board.Story!.HeroGroups.Add(figure.GroupId);
        var unit = room.Package.Units[0] with
        {
            Attributes = new() { ["skill"] = ["test-die", "test-die"] }
        };
        room = room with { Package = room.Package with { Units = [unit] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));

        var batch = new RuleBatch("检定批次");
        Apply(room, "interact", new
        {
            figureId = figure.Id,
            target = new { kind = "token", id = board.Tokens[0].Id }
        }, batch);
        Assert.Contains("最多 1 颗骰", batch.Choice!.Prompt);
        batch = Restore(batch);
        Context(room, batch).Resolve("pay");
        Assert.Equal("interact.checkRerollDie", batch.Choice!.Kind);
        batch = Restore(batch);
        Context(room, batch).Resolve("0");

        Assert.Null(batch.Choice);
        var roll = Assert.Single(board.Rolls);
        Assert.True(roll.Dice[0].Rerolled);
        Assert.False(roll.Dice[1].Rerolled);
        Assert.True(roll.Applied);
        Assert.NotNull(roll.Seed);
        Assert.True(roll.Test!.Passed);
        Assert.Equal(1, board.Figures[0].Strain);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, null)]
    public void InteractionTestRejectsInvalidStrainRerollLimit(int limit, int? cost)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null,
                new(["skill"], 2) { StrainReroll = cost, StrainRerollLimit = limit }));

        Assert.Throws<InvalidDataException>(() =>
            StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id)));
    }

    [Fact]
    public void InteractionTestUpdatesItsResultAfterEachReroll()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null,
                new(["tech"], 2) { StrainReroll = 1 }));
        var unit = room.Package.Units[0] with
        {
            Attributes = new() { ["tech"] = Enumerable.Repeat("test-die", 12).ToArray() }
        };
        var die = room.Package.Dice[0] with
        {
            Faces = Enumerable.Range(0, 6)
                .Select(surge => new DieFace(0, surge, 0, 0, 0, 0, null)).ToArray()
        };
        room = room with { Package = room.Package with { Units = [unit], Dice = [die] } };
        var board = room.Board;
        board.Story!.HeroGroups.Add(board.Figures[0].GroupId);
        var request = new
        {
            figureId = board.Figures[0].Id,
            target = new { kind = "token", id = board.Tokens[0].Id }
        };
        var batch = new RuleBatch("检定重掷");
        Apply(room, "interact", request, batch);
        var initial = Assert.Single(board.Rolls);
        var initialRolled = initial.Test!.Rolled;

        Context(room, batch).Resolve("pay");
        RuleBatchContext? finished = null;
        var changed = false;
        for (var index = 0; index < initial.Dice.Length; index++)
        {
            var reroll = Context(room, batch);
            reroll.Resolve(index.ToString());
            var roll = Assert.Single(board.Rolls);
            var current = roll.Test!;
            var expectedRolled = roll.Dice.Sum(item => die.Faces[item.Face].Surge);
            Assert.False(roll.Applied);
            Assert.Equal(expectedRolled, current.Rolled);
            Assert.Equal(expectedRolled, current.Total);
            Assert.Equal(expectedRolled >= current.Required, current.Passed);
            if (current.Rolled != initialRolled)
            {
                changed = true;
                finished = Context(room, batch);
                finished.Resolve("finish");
                break;
            }
        }

        Assert.True(changed);
        Assert.NotNull(finished);
        Assert.Contains(finished!.Logs, log => log.Text.Contains("检定「技术」"));
    }

    [Fact]
    public void CombinedCheckCannotUseTokenSpecificChecks()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(null, null)
            {
                CombineAttributes = true,
                ByTokenDef = new() { ["terminal"] = new("skill", 2) }
            }));

        Assert.Throws<InvalidDataException>(() =>
            StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id)));
    }

    [Theory]
    [InlineData(2, "pay", 0, 1)]
    [InlineData(2, "skip", 2, 2)]
    [InlineData(1, null, 1, 2)]
    public void CheckOffersThreatResponseBeforeRollingAndResumesAsTheActor(
        int threat, string? option, int remainingThreat, int total)
    {
        var room = WithMissionRules(NewRoom(surge: 2),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 2)
            {
                ThreatResponse = new(2, 1)
            }));
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        var board = room.Board;
        var figure = board.Figures[0];
        var threatIndex = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat);
        board.Trackers[threatIndex] = board.Trackers[threatIndex] with { Value = threat };
        board.Activation = new(figure.GroupId, "p2", figure.Id, 2, []);
        var preview = Preview(room, new { figureId = figure.Id, target = new { kind = "token", id = board.Tokens[0].Id } });
        Assert.Equal(option is not null, preview.Notes.Any(note => note.Contains("威胁")));
        Assert.Equal(1d, Assert.Single(preview.Options).Check!.Odds!.Pass, 10);
        var batch = new RuleBatch("互动批次");
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var context = new RuleBatchContext(room, board, "p2", new StoryEngine(room, board, 1), hooks, batch);
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            type = "interact", figureId = figure.Id, target = new { kind = "token", id = board.Tokens[0].Id }
        }, Database.Json));
        new BoardActions(room, board, "p2", input, context).Apply("interact");

        var reservedId = batch.Choice?.RollId;
        if (option is not null)
        {
            var pending = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal("interact.checkThreat", pending.Kind);
            Assert.Equal("p1", pending.Seat);
            Assert.Null(pending.View("p2").Options);
            var paused = room with { PendingBatch = batch };
            Assert.NotNull(reservedId);
            Assert.Equal(reservedId, ActionProjection.Create(paused, "p1").Choice!.RollId);
            var waiting = ActionProjection.Create(paused, "p2").Choice!;
            Assert.Equal(reservedId, waiting.RollId);
            Assert.Equal("决定是否花费威胁", waiting.WaitText);
            Assert.Null(ActionProjection.Create(paused, null).Choice!.RollId);
            Assert.Empty(board.Rolls);
            Assert.Equal(threat, board.Trackers[threatIndex].Value);
            Assert.Equal(2, board.Activation.ActionsLeft);

            room = Restore(room);
            board = room.Board;
            batch = Restore(batch);
            context = new(room, board, "p1", new StoryEngine(room, board, 1), hooks, batch);
            context.Resolve(option);
        }

        Assert.Null(batch.Choice);
        Assert.Equal("p2", context.Seat);
        Assert.Equal(remainingThreat, board.Trackers[threatIndex].Value);
        Assert.Equal(1, board.Activation!.ActionsLeft);
        var roll = Assert.Single(board.Rolls);
        if (option is not null)
            Assert.Equal(reservedId, roll.Id);
        Assert.Equal("p2", roll.Seat);
        var check = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal((2, total, total == 2), (check.Rolled, check.Total, check.Passed));
    }

    [Theory]
    [InlineData(1, true, "pay", 1)]
    [InlineData(1, true, "skip", 0)]
    [InlineData(2, true, null, 0)]
    [InlineData(0, false, null, 0)]
    public void CheckOffersStrainBonusBeforeDiceAndKeepsItOnResume(
        int strain, bool hero, string? option, int bonus)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 2)
            {
                StrainBonus = new(2, 1),
                ThreatResponse = option is null ? null : new(1, 1)
            }));
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        var board = room.Board;
        var figure = board.Figures[0] with { Strain = strain };
        board.Figures[0] = figure;
        if (hero)
            board.Story!.HeroGroups.Add(figure.GroupId);
        var threatIndex = board.Trackers.FindIndex(tracker => tracker.Id == ModePreset.Threat);
        board.Trackers[threatIndex] = board.Trackers[threatIndex] with { Value = 1 };
        board.Activation = new(figure.GroupId, "p2", figure.Id, 2, []);
        var batch = new RuleBatch("互动批次");
        var context = Apply(room, "interact", new
        {
            type = "interact", figureId = figure.Id, target = new { kind = "token", id = board.Tokens[0].Id }
        }, batch);

        if (option is not null)
        {
            var pending = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal("interact.checkStrainBonus", pending.Kind);
            Assert.Equal("p2", pending.Seat);
            Assert.Null(pending.View("p1").Options);
            Assert.Empty(board.Rolls);
            Assert.Equal(strain, board.Figures[0].Strain);
            Assert.Equal(2, board.Activation.ActionsLeft);

            room = Restore(room);
            board = room.Board;
            batch = Restore(batch);
            Context(room, batch).Resolve(option);
            Assert.Equal("interact.checkThreat", batch.Choice!.Kind);
            Assert.Empty(board.Rolls);
            Assert.Equal(strain, board.Figures[0].Strain);

            room = Restore(room);
            board = room.Board;
            batch = Restore(batch);
            var hooks = new RuleHooks();
            BoardActions.RegisterInteractionHooks(hooks);
            context = new(room, board, "p1", new StoryEngine(room, board, 1), hooks, batch);
            context.Resolve("skip");
        }

        Assert.Null(batch.Choice);
        Assert.Equal("p2", context.Seat);
        Assert.Equal(strain + 2 * bonus, board.Figures[0].Strain);
        Assert.Equal(1, board.Activation!.ActionsLeft);
        var roll = Assert.Single(board.Rolls);
        Assert.Equal("p2", roll.Seat);
        var check = Assert.IsType<InteractionTestView>(roll.Test);
        Assert.Equal(1, check.Rolled);
        Assert.Equal(bonus, check.SuccessModifier);
        Assert.Equal(1 + bonus, check.Total);
        Assert.Equal(bonus == 1, check.Passed);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("beforePublic")]
    [InlineData("passed")]
    public void HiddenTokenCheckRevealsAtConfiguredTimeAndContinuesOnTheMatchingDefinition(string reveal)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(null, 0)
            {
                ByTokenDef = new() { ["terminal"] = new("skill", 2) },
                Reveal = reveal,
                OncePassed = true
            }));
        room.Board.Tokens[0] = room.Board.Tokens[0] with { FaceUp = false };
        var scene = Assert.Single(room.Package.Scenarios);
        var matching = new StoryEventDef("found", "找到零件", null,
            new("token") { Refs = ["controls"], State = "interacted", DefId = "terminal" },
            null, null, null, null, null, []);
        var other = matching with { Id = "other", When = matching.When with { DefId = "tool" } };
        var flipped = matching with { Id = "revealed", When = matching.When with { State = "flipped" } };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = scene.Script! with { Events = [flipped, matching, other] } }] } };
        var actor = room.Board.Figures[0];
        var tokenId = room.Board.Tokens[0].Id;
        var payload = new { figureId = actor.Id, target = new { kind = "token", id = tokenId } };
        Assert.Null(Assert.Single(StoryVisibility.Tokens(room, "p2")).DefId);

        InteractInStory(room, payload);

        Assert.False(Assert.Single(room.Board.Rolls).Test!.Passed);
        var publicBeforeRoll = reveal == "beforePublic";
        Assert.Equal(publicBeforeRoll ? ["revealed"] : Array.Empty<string>(), room.Board.Story!.Events.Select(item => item.Id));
        Assert.Equal(publicBeforeRoll ? "terminal" : null, Assert.Single(StoryVisibility.Tokens(room, null)).DefId);
        Assert.Equal(reveal != "passed" ? "terminal" : null, Assert.Single(StoryVisibility.Tokens(room, "p2")).DefId);

        room = Restore(room);
        InteractInStory(room, payload);

        Assert.True(room.Board.Rolls[^1].Test!.Passed);
        Assert.Equal(reveal == "before" ? ["found"] : new[] { "revealed", "found" },
            room.Board.Story!.Events.Select(item => item.Id));
        Assert.Equal(reveal == "before" ? null : "terminal", Assert.Single(StoryVisibility.Tokens(room, null)).DefId);
        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(room.Board.Figures[0]));
        Assert.Throws<OperationError>(() => InteractInStory(room, payload));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void FinalTokenCheckResumesStoryChoiceAndIdentifiesTheTester(bool passed, bool hero)
    {
        var room = WithMissionRules(NewRoom(surge: passed ? 1 : 0),
            new("inspect", new("token", "controls"), null, null,
                new(["skill"], 1) { StrainReroll = hero ? 1 : null, StrainRerollLimit = hero ? 1 : null }));
        var actor = room.Board.Figures[0];
        BoardActions.AddGroup(room.Board, room.Package.Units.Single(), "p2", "另一名步兵");
        var other = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 2, Y = 1 };
        if (hero)
            room.Board.Story!.HeroGroups.Add(actor.GroupId);
        var token = Assert.Single(room.Board.Tokens);
        var scene = Assert.Single(room.Package.Scenarios);
        var check = new StoryCondition("token") { Refs = ["controls"], State = "checked", Seat = "p2" };
        var choose = new StoryEventDef("choose", "查看读数", null, check, null, null, null, null, null, [])
        {
            Choice = new("p2", ["continue"])
        };
        var confirm = new StoryEventDef("continue", "确认", null, new("manual"), null, "manual", null, null,
            new("确认读数", null), []);
        var adjust = new StoryAction("figure.adjust") { ByActor = true, Damage = 1 };
        var claim = new StoryEventDef("claim", "拿取", null, check with { Passed = true }, "eachMatch", null, null, null, null,
            [adjust, new("token.remove") { ByActor = true, Reason = "claimed" }]);
        var discard = claim with
        {
            Id = "discard", Name = "弃置", When = check with { Passed = false },
            Actions = [adjust, new("token.remove") { ByActor = true, Reason = "removed" }]
        };
        var heroCheck = new StoryEventDef("hero-check", "英雄操作", null,
            check with { Selector = new(null, null, null, null, true, null) },
            null, null, null, null, null, []);
        var success = new StoryEventDef("interacted", "互动成功", null, check with { State = "interacted" },
            null, null, null, null, null, []);
        var script = scene.Script! with { Events = [choose, confirm, claim, discard, heroCheck, success] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        StoryBatch.Register(hooks);
        var afterInteraction = 0;
        hooks.Register(RuleTiming.InteractAfter, RuleHookScope.Mission, 0, "test.interact", (_, _) => afterInteraction++);
        var batch = new RuleBatch("检定批次");
        var context = new RuleBatchContext(room, room.Board, "p2", new StoryEngine(room, room.Board, 1), hooks, batch);
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            figureId = actor.Id, target = new { kind = "token", id = token.Id }
        }, Database.Json));
        new BoardActions(room, room.Board, "p2", input, context).Apply("interact");
        if (hero)
        {
            Assert.Equal("interact.checkStrainReroll", batch.Choice?.Kind);
            Assert.Empty(room.Board.Story!.Events);
            context.Resolve("pay");
            context.Resolve("0");
        }
        context.Drain();

        Assert.Equal("story.event", batch.Choice?.Kind);
        Assert.Equal(passed, Assert.Single(room.Board.Rolls).Test!.Passed);
        Assert.Single(room.Board.Tokens);

        room = Restore(room);
        var restored = new RuleBatchContext(room, room.Board, "p2", new StoryEngine(room, room.Board, 1), hooks, Restore(batch));
        restored.Resolve("continue");
        restored.Drain();

        Assert.Empty(room.Board.Tokens);
        Assert.Equal(1, Assert.Single(room.Board.Figures, figure => figure.Id == actor.Id).Damage);
        Assert.Equal(0, Assert.Single(room.Board.Figures, figure => figure.Id == other.Id).Damage);
        var story = room.Board.Story!;
        Assert.Equal(new StoryTokenRemoval(passed ? "claimed" : "removed", "p2",
            ClaimantFigureId: passed ? actor.Id : null), story.RemovedTokens["controls"]);
        Assert.Single(story.Events, entry => entry.Id == (passed ? "claim" : "discard"));
        Assert.DoesNotContain(story.Events, entry => entry.Id == (passed ? "discard" : "claim"));
        Assert.Equal(hero, story.Events.Any(entry => entry.Id == "hero-check"));
        Assert.Equal(passed, story.Events.Any(entry => entry.Id == "interacted"));
        Assert.Equal(passed ? 1 : 0, afterInteraction);
    }

    [Fact]
    public void DynamicallyPlacedTokensShareARuleButRetainAndResolveChecksPerInstance()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("disarm", new("token", null) { DefId = "terminal" }, null, null, new(["skill"], 2)));
        room.Board.Tokens.Clear();
        room.Board.Story!.Tokens.Clear();
        var scene = Assert.Single(room.Package.Scenarios);
        var first = new StoryAction("token.place") { DefId = "terminal", X = 0, Y = 1 };
        var place = new StoryEventDef("place", "放置装置", null, new("manual"), null,
            "manual", null, null, new("放置装置", null), [first, first with { X = 1, Y = 1 }]);
        var present = new StoryCondition("token") { DefId = "terminal", State = "present" };
        var disarm = new StoryEventDef("disarm", "拆除装置", null,
            present with { State = "interacted" }, "eachMatch", null, null, null, null,
            [new("token.remove") { Reason = "disarmed" }]);
        var clear = new StoryEventDef("clear", "装置已清除", null, new("not") { Condition = present },
            null, null, null, null, null, []);
        room = room with { Package = room.Package with
        {
            Scenarios = [scene with { Script = scene.Script! with { Events = [place, disarm, clear] } }]
        } };

        new StoryEngine(room, room.Board, 1).Trigger("place", default);
        Assert.True(StoryEngine.MatchesBoard(room, room.Board, present with { MinCount = 2 }));
        var actor = room.Board.Figures[0].Id;
        var firstId = room.Board.Tokens[0].Id;
        var secondId = room.Board.Tokens[1].Id;
        object Request(string id) => new { figureId = actor, target = new { kind = "token", id } };

        InteractInStory(room, Request(firstId), seq: 2);
        Assert.Equal(1, room.Board.Rolls[^1].Test!.Retained);
        InteractInStory(room, Request(secondId), seq: 3);
        Assert.Equal(1, room.Board.Rolls[^1].Test!.Retained);
        Assert.Equal(2, room.Board.Tokens.Count);
        room = Restore(room);

        InteractInStory(room, Request(firstId), seq: 4);
        Assert.Equal(secondId, Assert.Single(room.Board.Tokens).Id);
        Assert.DoesNotContain(room.Board.Story!.Events, item => item.Id == "clear");
        InteractInStory(room, Request(secondId), seq: 5);
        Assert.Empty(room.Board.Tokens);
        Assert.Contains(room.Board.Story!.Events, item => item.Id == "clear");
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void CheckCanBeAttemptedOnlyOncePerTargetInstance(int successes, bool passes)
    {
        var room = WithMissionRules(NewRoom(surge: successes),
            new("inspect", new("token", null) { DefId = "terminal" }, null, null,
                new(["skill"], 2) { OncePerTarget = true }) { MovementPointCost = 1 });
        var first = Assert.Single(room.Board.Tokens);
        var second = first with { Id = "second-controls", X = 1 };
        room.Board.Tokens.Add(second);
        room.Board.Story!.Tokens.Add(second.Id, new("second", null));
        var actor = room.Board.Figures[0];
        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p2", "同伴");
        var companion = room.Board.Figures[1] = room.Board.Figures[1] with { X = 0, Y = 1 };
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        room.Board.ActionState = new() { BaseActions = 2, MovementPoints = 2 };
        object Request(TokenView target) => new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = target.Id } };

        InteractInStory(room, Request(first));
        var test = Assert.Single(room.Board.Rolls).Test!;
        Assert.Equal(passes, test.Passed);
        Assert.Equal(0, test.Retained);

        room = Restore(room);
        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.DoesNotContain(first.Id, actions.InteractionTargetIds(actor));
        Assert.DoesNotContain(first.Id, actions.InteractionTargetIds(companion));
        Assert.Contains(second.Id, actions.InteractionTargetIds(actor));
        Assert.Throws<OperationError>(() => InteractInStory(room, Request(first), seq: 2));
        Assert.Equal(1, room.Board.ActionState!.MovementPoints);

        InteractInStory(room, Request(second), seq: 3);
        Assert.Equal(2, room.Board.Rolls.Count);
        Assert.Equal(0, room.Board.ActionState!.MovementPoints);
        Assert.Equal(2, room.Board.Activation!.ActionsLeft);
    }

    [Fact]
    public void ProtectedGroupTakesDamageOnlyAfterItsInteractionCheckIsFinal()
    {
        const string reference = "foreman";
        var stats = new StoryGroupStats { InteractionDamageOnly = true, NoDamageRecovery = true };
        var interaction = new StoryInteraction("challenge", new("figure", reference), new("p2", null, null, null, null),
            null, new(["skill"], 0) { DamagePerSuccess = 2, StrainReroll = 1 });
        var room = WithMissionRules(NewRoom(surge: 1), interaction);
        var scene = Assert.Single(room.Package.Scenarios);
        var unit = Assert.Single(room.Package.Units);
        scene = scene with
        {
            Script = scene.Script! with
            {
                Setup = new([new(reference, unit.Id, "p1", false, null, [[0, 1]]) { Stats = stats }],
                    null, null, null, null, null)
            }
        };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));

        var actor = room.Board.Figures[0];
        room.Board.Story!.HeroGroups.Add(actor.GroupId);
        BoardActions.AddGroup(room.Board, unit, "p1", "主管");
        var target = room.Board.Figures[1] = room.Board.Figures[1] with { X = 0, Y = 1 };
        room.Board.Story.Groups.Add(reference, target.GroupId);
        room.Board.Story.GroupStats.Add(target.GroupId, stats);
        BoardActions.AddGroup(room.Board, unit, "p1", "助手");
        var other = room.Board.Figures[2] = room.Board.Figures[2] with { X = 2, Y = 1 };
        var direct = Context(room, new RuleBatch("伤害批次"));
        FigureView Target() => room.Board.Figures.Single(item => item.Id == target.Id);

        FigureDamage.ApplyDamage(direct, target.Id, 3);
        FigureDamage.ChangeStrain(direct, target.Id, StrainMode.Suffer, 2);
        FigureDamage.AdjustFromStory(direct, Target(), 2, 0, [], [], null);
        Assert.Equal(0, Target().Damage);
        Assert.Equal(2, FigureDamage.ApplyDamage(direct, other.Id, 2).Damage);

        var request = new { figureId = actor.Id, target = new { kind = "figure", id = target.Id } };
        var batch = new RuleBatch("检定批次");
        var context = Apply(room, "interact", request, batch);
        context.Drain();
        Assert.Equal("interact.checkStrainReroll", batch.Choice!.Kind);
        Assert.Equal(0, Target().Damage);
        room = Restore(room);
        batch = Restore(batch);
        Context(room, batch).Resolve("pay");
        Context(room, batch).Resolve("0");
        Assert.Equal(0, Target().Damage);
        room = Restore(room);
        batch = Restore(batch);
        Context(room, batch).Resolve("finish");
        Assert.Equal(2, Target().Damage);
        Assert.Equal(1, room.Board.Figures[0].Strain);

        direct = Context(room, new RuleBatch("恢复批次"));
        FigureDamage.RecoverDamage(direct, target.Id, 1);
        FigureDamage.AdjustFromStory(direct, Target(), -1, 0, [], [], null);
        Assert.Equal(2, Target().Damage);
        Assert.Equal(1, FigureDamage.RecoverDamage(direct, other.Id, 1).Damage);

        batch = new RuleBatch("第二次检定");
        Apply(room, "interact", request, batch).Drain();
        Context(room, batch).Resolve("skip");
        Assert.Equal(4, Target().Damage);

        batch = new RuleBatch("第三次检定");
        Apply(room, "interact", request, batch).Drain();
        Context(room, batch).Resolve("skip");
        Assert.True(Target().Defeated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DamagePerSuccessRequiresAPositiveValueAndAFigureTarget(int amount)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null,
                new(["skill"], 0) { DamagePerSuccess = amount }));
        Assert.Throws<InvalidDataException>(() =>
            StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id)));
    }

    [Fact]
    public void NearbyGuardReducesOnlyTheCurrentAttemptWithoutRetainingSuccesses()
    {
        var room = WithMissionRules(NewRoom(surge: 2),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 2)
            {
                RetainSuccesses = false,
                Penalty = new(2, new("p1", null, null, null, null), 1)
            }));
        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p1", "守卫");
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 1, Y = 1 };
        var payload = new { figureId = room.Board.Figures[0].Id, target = new { kind = "token", id = room.Board.Tokens[0].Id } };

        InteractInStory(room, payload);

        var failed = Assert.Single(room.Board.Rolls).Test!;
        Assert.Equal((2, 1, 1, 0, false), (failed.Rolled, failed.Penalty, failed.Total, failed.Retained, failed.Passed));
        Assert.Empty(room.Board.Interaction.RetainedSuccesses);
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 3, Y = 1 };

        InteractInStory(room, payload);

        Assert.True(room.Board.Rolls[^1].Test!.Passed);
        Assert.Equal(0, room.Board.Rolls[^1].Test!.Penalty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FirstInteractionIsFreeEvenIfCheckFailsAndRetryCostsOneAction(int successes)
    {
        var interaction = JsonSerializer.Deserialize<StoryInteraction>(
            """
            {"id":"inspect","target":{"kind":"token","ref":"controls"},"firstFreePerActivation":true,
             "check":{"attributes":["skill"],"requiredSuccesses":1,"retainSuccesses":false}}
            """, Database.Json)!;
        var room = WithMissionRules(NewRoom(successes), interaction);
        var actor = room.Board.Figures[0];
        var target = new { kind = "token", id = room.Board.Tokens[0].Id };
        object Request(string id) => new { type = "interact", figureId = id, target };
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 1, []) { Id = "first" };
        room.Board.ActionState = new() { BaseActions = 2 };
        bool HasFree() => new BoardActions(room, room.Board, "p2", default).HasFreeInteraction(actor);
        string Label()
        {
            new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor, out _, out var labels);
            return labels![target.id];
        }

        Assert.True(HasFree());
        Assert.Contains("不花行动", Label());
        InteractInStory(room, Request(actor.Id));
        Assert.Equal(successes == 1, Assert.Single(room.Board.Rolls).Test!.Passed);
        Assert.Equal(1, room.Board.Activation!.ActionsLeft);
        room = Restore(room);
        Assert.False(HasFree());
        Assert.DoesNotContain("不花行动", Label());
        InteractInStory(room, Request(actor.Id), seq: 2);
        Assert.Equal(2, room.Board.Rolls.Count);
        Assert.Equal(0, room.Board.Activation!.ActionsLeft);
        Assert.Throws<OperationError>(() => InteractInStory(room, Request(actor.Id), seq: 3));

        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p2", "同伴");
        var other = room.Board.Figures[1] = room.Board.Figures[1] with { X = 1, Y = 1 };
        room.Board.Activation = new(other.GroupId, "p2", other.Id, 2, []) { Id = "second" };
        room.Board.ActionState = new() { BaseActions = 2 };
        InteractInStory(room, Request(other.Id), seq: 4);
        Assert.Equal(2, room.Board.Activation!.ActionsLeft);

        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 0, []) { Id = "third" };
        room.Board.ActionState = new() { BaseActions = 2, ActionsSpent = true };
        Assert.True(HasFree());
        InteractInStory(room, Request(actor.Id), seq: 5);
        Assert.Equal(4, room.Board.Rolls.Count);
        Assert.False(HasFree());
    }

    [Fact]
    public void MissionCheckCanBeUsedOncePerFigureActivation()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 99) { OncePerActivation = true }));
        var actor = room.Board.Figures[0];
        var tokenId = room.Board.Tokens[0].Id;
        var request = new { figureId = actor.Id, target = new { kind = "token", id = tokenId } };
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "activation-one" };

        InteractInStory(room, request);

        Assert.False(Assert.Single(room.Board.Rolls).Test!.Passed);
        Assert.DoesNotContain(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));
        room.Board.Activation = room.Board.Activation! with { Id = "activation-two", ActionsLeft = 2 };
        Assert.Contains(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));
    }

    [Fact]
    public void InteractionWithoutCheckCanBeLimitedAcrossTargetsPerActivation()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("fire", new("token", null) { DefId = "terminal" }, null, null, null) { OncePerActivation = true });
        var board = room.Board;
        var actor = board.Figures[0];
        var first = board.Tokens[0];
        var second = first with { Id = "second-controls" };
        board.Tokens.Add(second);
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "activation-one" };
        HashSet<string> Targets() => [.. new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor)];
        Assert.Superset(new HashSet<string> { first.Id, second.Id }, Targets());

        InteractInStory(room, new { figureId = actor.Id, target = new { kind = "token", id = first.Id } });

        room = Restore(room);
        Assert.DoesNotContain(first.Id, Targets());
        Assert.DoesNotContain(second.Id, Targets());
        room.Board.Activation = room.Board.Activation! with { Id = "activation-two", ActionsLeft = 2 };
        Assert.Contains(second.Id, Targets());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AllyChecksUseFixedSuccessesAndShareProgressAcrossAttempts(int successes)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), new("p2", null, "soldier", false, null), null, new(["skill"], 2)
            {
                OncePassed = true
            }));
        var ally = room.Package.Units[0] with { Attributes = null, FixedAttributeSuccesses = successes };
        room = room with { Package = room.Package with { Units = [ally] } };
        var figure = room.Board.Figures[0];
        var tokenId = room.Board.Tokens[0].Id;
        var request = new { figureId = figure.Id, target = new { kind = "token", id = tokenId } };

        Assert.Contains(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(figure));
        InteractInStory(room, request);

        var first = Assert.Single(room.Board.Rolls);
        Assert.Empty(first.Dice);
        Assert.Null(first.Seed);
        var check = Assert.IsType<InteractionTestView>(first.Test);
        Assert.Equal((0, successes, successes, false), (check.Rolled, check.Total, check.Retained, check.Passed));
        Assert.Equal(successes, check.AutomaticSuccesses);

        room = Restore(room);
        Assert.Equal(successes, Assert.Single(room.Board.Rolls).Test!.AutomaticSuccesses);
        InteractInStory(room, request);

        var second = room.Board.Rolls[^1].Test!;
        Assert.Equal(2 * successes, second.Total);
        Assert.Equal(successes == 1, second.Passed);
        Assert.Empty(room.Board.Interaction.RetainedSuccesses);
        var targets = new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(figure);
        Assert.Equal(successes == 0, targets.Contains(tokenId));
    }

    [Fact]
    public void DifferentEligibleActorsShareTheSameTargetCheck()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 2) { OncePassed = true })
            {
                Actors = [new("p2", null, null, true, false), new("p2", null, "helper", false, null)]
            });
        var board = room.Board;
        var hero = board.Figures[0];
        board.Story!.HeroGroups.Add(hero.GroupId);
        var helperUnit = room.Package.Units[0] with { Id = "helper", Attributes = null, FixedAttributeSuccesses = 1 };
        room = room with { Package = room.Package with { Units = [.. room.Package.Units, helperUnit] } };
        BoardActions.AddGroup(board, helperUnit, "p2", "助手");
        var helper = board.Figures[1] = board.Figures[1] with { X = 1, Y = 1 };
        var tokenId = Assert.Single(board.Tokens).Id;
        var target = new { kind = "token", id = tokenId };
        var actions = new BoardActions(room, board, "p2", default);
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(hero with { Flags = new() { ["wounded"] = true } }));

        InteractInStory(room, new { figureId = hero.Id, target });
        Assert.Equal(1, Assert.Single(board.Rolls).Test!.Retained);
        InteractInStory(room, new { figureId = helper.Id, target });

        Assert.True(board.Rolls[^1].Test!.Passed);
        Assert.Empty(board.Interaction.RetainedSuccesses);
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(hero));
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(helper));
    }

    [Theory]
    [InlineData("skill", true)]
    [InlineData("nerve", false)]
    public void HeroInteractionPermissionRespectsAttributeAndKeepsProgress(string attribute, bool allowed)
    {
        var rule = new StoryInteraction("inspect", new("token", "controls"),
            new("p2", null, null, true, false), null, new([attribute], 2) { OncePassed = true });
        var room = WithMissionRules(NewRoom(surge: 1), rule);
        var board = room.Board;
        var unit = room.Package.Units[0] with { Attributes = null, FixedAttributeSuccesses = 1 };
        var permission = new EffectDef("field-access", 1, new("unit", unit.Id), "passive",
            [RuleTiming.InteractCheck], [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"allowHeroInteraction","attributes":["skill"]}""", Database.Json)!]);
        room = room with { Package = room.Package with { Units = [unit], Effects = [permission] } };
        EffectValidation.Validate(room.Package, room.Package.Dice.ToDictionary(die => die.Id));
        var actor = board.Figures[0];
        var tokenId = Assert.Single(board.Tokens).Id;
        var target = new { kind = "token", id = tokenId };
        var request = new { figureId = actor.Id, target };
        var actions = new BoardActions(room, board, "p2", default);

        board.Story!.HeroGroups.Add(actor.GroupId);
        InteractInStory(room, request);
        Assert.Equal(1, Assert.Single(board.Rolls).Test!.Retained);
        board.Story.HeroGroups.Clear();

        Assert.Equal(allowed, actions.InteractionTargetIds(actor).Contains(tokenId));
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(actor with { Flags = new() { ["wounded"] = true } }));
        if (!allowed)
        {
            Assert.Throws<OperationError>(() => InteractInStory(room, request));
            return;
        }
        InteractInStory(room, request);
        Assert.True(board.Rolls[^1].Test!.Passed);
        Assert.Equal(1, board.Rolls[^1].Test!.AutomaticSuccesses);
        Assert.Empty(board.Interaction.RetainedSuccesses);
    }

    [Fact]
    public void EffectInteractionHeroPermissionAndBonusSurviveTheTargetChoice()
    {
        var rule = new StoryInteraction("inspect", new("token", "controls"),
            new("p2", null, null, true, null), null, new(["skill"], 2));
        var room = WithMissionRules(NewRoom(surge: 1), rule);
        var actor = room.Board.Figures[0];
        var tokenId = Assert.Single(room.Board.Tokens).Id;
        var effect = new EffectDef("field-inspection", 1, new("unit", actor.UnitDefId), "activated",
            [RuleTiming.EffectActivate], [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"chooseInteract","asHero":true,"bonusSuccesses":1}""", Database.Json)!]);
        EffectValidation.Validate(room.Package with { Effects = [effect] }, room.Package.Dice.ToDictionary(die => die.Id));
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p2", actor.Id);
        var state = new EffectContinuation(source, new(RuleTiming.EffectActivate, "field-inspection", null),
            new("p2", actor.Id, Values: EffectRuntime.Fields(("activation.figure", actor.Id))));
        state.Steps.Add(new(effect.Operations[0], null));
        var batch = new RuleBatch("field-inspection");
        var context = Context(room, batch);
        Assert.DoesNotContain(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));

        var execution = new EffectExecution(context, state);
        var candidate = new ConditionExpr("hasInteractionCandidate") { Ref = "source.figure", AsHero = true };
        room.Board.Figures[0] = actor with { X = 3 };
        Assert.False(execution.Matches(candidate));
        room.Board.Figures[0] = actor;
        Assert.True(execution.Matches(candidate));
        execution.Continue();
        Assert.Equal("interact.choose", batch.Choice!.Kind);
        var option = Assert.Single(batch.Choice.Options, choice => choice.Label.Contains("终端"));
        var resumed = Context(room, Restore(batch));
        resumed.Resolve(option.Id);
        resumed.Drain();

        var check = Assert.Single(room.Board.Rolls).Test!;
        Assert.True(check.Passed);
        Assert.Equal(2, check.Total);
        Assert.DoesNotContain(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));
    }

    [Fact]
    public void MissionCheckUsesCurrentTrackerThresholdAndKeepsProgress()
    {
        var delta = JsonSerializer.SerializeToElement(new { trackerId = "parts", multiplier = -1 });
        var room = WithMissionRules(NewRoom(surge: 1),
            new("repair", new("token", "controls"), null, null, new(["skill"], 4) { RequiredSuccessesDelta = delta }));
        var board = room.Board;
        board.Trackers.Add(new("parts", "配件", null, 1));
        var request = new { figureId = board.Figures[0].Id, target = new { kind = "token", id = board.Tokens[0].Id } };

        InteractInStory(room, request);
        var first = Assert.Single(board.Rolls).Test!;
        Assert.Equal(3, first.Required);
        Assert.False(first.Passed);

        var partsIndex = board.Trackers.FindIndex(tracker => tracker.Id == "parts");
        board.Trackers[partsIndex] = board.Trackers[partsIndex] with { Value = 2 };
        InteractInStory(room, request, seq: 2);
        var second = board.Rolls[^1].Test!;
        Assert.Equal(2, second.Required);
        Assert.Equal(2, second.Total);
        Assert.True(second.Passed);

        board.Trackers[partsIndex] = board.Trackers[partsIndex] with { Value = 5 };
        InteractInStory(room, request, seq: 3);
        Assert.Equal(1, board.Rolls[^1].Test!.Required);
    }

    [Fact]
    public void StoryDistanceAfterFailedCheckUsesOnlyTheTesterAcrossAChoice()
    {
        var room = WithMissionRules(NewRoom(surge: 0),
            new("inspect", new("token", "controls"), null, null, new(["skill"], 1)));
        var actor = Assert.Single(room.Board.Figures);
        BoardActions.AddGroup(room.Board, room.Package.Units.Single(), "p2", "观察员");
        room.Board.Figures[1] = room.Board.Figures[1] with { X = 3, Y = 0 };
        var scene = room.Package.Scenarios.Single();
        var story = room.Board.Story!;
        foreach (var (id, x) in new[] { ("near", 0), ("far", 3) })
        {
            room.Board.Tokens.Add(new(id, "terminal", "信标", null, x, 1, true, null));
            story.Tokens.Add(id, new(id, null));
        }

        var failed = new StoryCondition("token") { Refs = ["controls"], State = "checked", Passed = false };
        var near = new StoryCondition("figure")
        {
            State = "inside", ByActor = true, Within = 1, Refs = ["near"],
            Selector = new(null, null, null, "p2", null, null)
        };
        var choose = new StoryEventDef("choose", "检查读数", null, failed, null, null, null, null, null, [])
        {
            Choice = new("p2", ["continue"])
        };
        var confirm = new StoryEventDef("continue", "确认", null, new("manual"), null, "manual", null, null,
            new("确认读数", null), []);
        var match = new StoryEventDef("near", "靠近信标", null, near, null, null, null, null, null, []);
        scene = scene with
        {
            Tokens = [.. scene.Tokens, new("terminal", 0, 1) { Ref = "near" }, new("terminal", 3, 1) { Ref = "far" }],
            Script = scene.Script! with { Events = [choose, confirm, match, match with { Id = "far", When = near with { Refs = ["far"] } }] }
        };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        Assert.False(StoryEngine.MatchesBoard(room, room.Board, near));

        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        StoryBatch.Register(hooks);
        var batch = new RuleBatch("检定批次");
        var context = new RuleBatchContext(room, room.Board, "p2", new StoryEngine(room, room.Board, 1), hooks, batch);
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            figureId = actor.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id }
        }, Database.Json));
        new BoardActions(room, room.Board, "p2", input, context).Apply("interact");
        context.Drain();
        Assert.Equal("story.event", batch.Choice?.Kind);

        room = Restore(room);
        var restored = new RuleBatchContext(room, room.Board, "p2", new StoryEngine(room, room.Board, 1), hooks, Restore(batch));
        restored.Resolve("continue");
        restored.Drain();
        Assert.Contains(room.Board.Story!.Events, entry => entry.Id == "near");
        Assert.DoesNotContain(room.Board.Story.Events, entry => entry.Id == "far");
    }

    [Fact]
    public void FixedTokenAlsoAcceptsActorsOnItsPlatform()
    {
        var interaction = new StoryInteraction("use", new("token", "controls"), null, null, null)
            { ActorRegionId = "platform" };
        var room = WithMissionRules(NewRoom(surge: 1), interaction);
        var scene = Assert.Single(room.Package.Scenarios);
        var maps = room.Package.Maps.ToDictionary(map => map.Id);
        Assert.Throws<InvalidDataException>(() => StoryValidation.Validate(room.Package, maps));

        var platform = new StoryRegion("platform", "平台", null, [[3, 0]], null);
        scene = scene with { Script = scene.Script! with { Regions = [platform] } };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        StoryValidation.Validate(room.Package, maps);

        var board = room.Board;
        var actions = new BoardActions(room, board, "p2", default);
        var tokenId = Assert.Single(board.Tokens).Id;
        Assert.Contains(tokenId, actions.InteractionTargetIds(board.Figures[0]));
        board.Figures[0] = board.Figures[0] with { X = 2 };
        Assert.DoesNotContain(tokenId, actions.InteractionTargetIds(board.Figures[0]));
        board.Figures[0] = board.Figures[0] with { X = 3 };
        Assert.Contains(tokenId, actions.InteractionTargetIds(board.Figures[0]));
    }

    [Fact]
    public void ClosedDoorInteractionSwitchesStagesAndMovesOnlyObjectsOnThePlatform()
    {
        var interaction = new StoryInteraction("call-platform", new("door", "platform-door"), null, null, null)
        {
            KeepDoorClosed = true,
            ActorRegionId = "platform",
            MovementPointCost = 2
        };
        var room = WithMissionRules(NewRoom(surge: 1), interaction);
        var board = room.Board;
        var door = new StoryDoor("platform-door", ["v:1,0"], "平台门") { Locked = true };
        var upper = new StoryRegion("platform", "搬运台", null, [[3, 0]], null);
        var lower = upper with { Cells = [[3, 1]] };
        var lowerDoor = door with { EdgeIds = ["v:1,1"] };
        var lowerMap = board.Map with { Id = "lower-floor", Edges = [new("v:1,1", "door", false)] };
        var scene = Assert.Single(room.Package.Scenarios);
        var script = scene.Script! with
        {
            Doors = [door],
            Regions = [upper],
            MapStages = [new("lower-floor", lowerMap, [lower], [lowerDoor])],
            Events =
            [
                Switch("initial", "lower-floor", 1),
                Switch("lower-floor", "initial", -1),
                new("opened", "打开门", null, new("door") { DoorId = door.Id, State = "opened" },
                    null, "auto", null, null, null, null)
            ]
        };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        DoorObjects.Initialize(board, [door]);
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        board.ActionState = new() { BaseActions = 2, MovementPoints = 1 };
        var request = new { type = "interact", figureId = actor.Id, target = new { kind = "door", id = door.Id } };

        Assert.Throws<OperationError>(() => InteractInStory(room, request));
        Assert.Equal(1, board.ActionState.MovementPoints);
        board.ActionState = board.ActionState with { MovementPoints = 7 };
        board.Figures[0] = actor with { X = 2 };
        Assert.Throws<OperationError>(() => InteractInStory(room, request));
        Assert.Equal(7, board.ActionState.MovementPoints);
        Assert.Equal("initial", board.Story!.MapStageId);

        board.Figures[0] = actor;
        InteractInStory(room, request);
        Assert.Equal("lower-floor", board.Story.MapStageId);
        Assert.Equal(actor, board.Figures[0]);
        Assert.Equal(5, board.ActionState.MovementPoints);
        Assert.True(board.DoorObjects[door.Id].Locked);
        Assert.False(Assert.Single(board.Map.Edges).Open);

        board.Figures[0] = actor with { X = 3, Y = 1 };
        var outside = Assert.Single(board.Tokens);
        var cargo = outside with { Id = "平台货物", X = 3, Y = 1 };
        board.Tokens.Add(cargo);
        InteractInStory(room, request, seq: 2);
        Assert.Equal("initial", board.Story.MapStageId);
        Assert.Equal((3, 0), (board.Figures[0].X, board.Figures[0].Y));
        Assert.Equal(cargo with { Y = 0 }, board.Tokens[1]);
        Assert.Equal(outside, board.Tokens[0]);
        Assert.True(board.DoorObjects[door.Id].Locked);
        Assert.False(Assert.Single(board.Map.Edges).Open);

        InteractInStory(room, request, seq: 3);
        Assert.Equal("lower-floor", board.Story.MapStageId);
        Assert.Equal((3, 1), (board.Figures[0].X, board.Figures[0].Y));
        Assert.Equal(cargo, board.Tokens[1]);
        Assert.Equal(1, board.ActionState.MovementPoints);
        Assert.Equal(2, board.Activation!.ActionsLeft);
        Assert.DoesNotContain("opened", board.Story.LastTriggered.Keys);

        StoryEventDef Switch(string from, string to, int dy) => new($"switch-{to}", "搬运台换层", null,
            new("all") { Conditions = [new("mapStage") { StageId = from }, new("door") { DoorId = door.Id, State = "interacted" }] },
            "eachMatch", "auto", null, null, null,
            [new("map.switch") { StageId = to, Offset = JsonSerializer.SerializeToElement(new[] { 0, dy }), OffsetRegionId = upper.Id }]);
    }

    [Theory]
    [InlineData(true, 0, false, false)]
    [InlineData(true, 1, true, false)]
    [InlineData(false, 1, true, true)]
    public void DoorInteractionSignalsOnlyAfterACompletedCheck(bool keepClosed, int surge, bool interacted, bool opened)
    {
        var room = WithMissionRules(NewRoom(surge),
            new("use-door", new("door", "v:1,0"), null, null, new(["skill"], 1)) { KeepDoorClosed = keepClosed });
        var scene = Assert.Single(room.Package.Scenarios);
        StoryEventDef Event(string state) => new(state, state, null,
            new("door") { DoorId = "v:1,0", State = state }, null, "auto", null, null, null, null);
        var script = scene.Script! with { Events = [Event("opened"), Event("interacted")] };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };

        InteractInStory(room, new { figureId = room.Board.Figures[0].Id, target = new { kind = "door", id = "v:1,0" } });

        Assert.Equal(interacted, room.Board.Story!.LastTriggered.ContainsKey("interacted"));
        Assert.Equal(opened, room.Board.Story.LastTriggered.ContainsKey("opened"));
        Assert.Equal(opened, Assert.Single(room.Board.Map.Edges).Open);
    }

    private static void InteractInStory(RoomState room, object payload, int seq = 1)
    {
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var previous = room with { Board = room.Board with { } };
        var context = new RuleBatchContext(previous, room.Board, "p2", new StoryEngine(previous, room.Board, seq), hooks, new("互动批次"));
        var input = new OperationInput(JsonSerializer.SerializeToElement(payload, Database.Json));
        new BoardActions(room, room.Board, "p2", input, context).Apply("interact");
        context.Drain();
    }

    [Fact]
    public void MissionTokenRequiresHealthyActorAndNoHealthyGuardInRange()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("work", new("token", "controls"), new("p2", null, "soldier", null, false),
                new(2, new("p1", null, null, null, false)), null));
        var board = room.Board;
        var actor = board.Figures[0];
        var marker = board.Tokens[0];
        BoardActions.AddGroup(board, room.Package.Units[0], "p1", "守卫");
        board.Figures[1] = board.Figures[1] with { X = 2, Y = 1 };
        var actions = new BoardActions(room, board, "p2", default);
        var request = new { figureId = actor.Id, target = new { kind = "token", id = marker.Id } };

        Assert.DoesNotContain(marker.Id, actions.InteractionTargetIds(actor));
        Assert.Throws<OperationError>(() => Apply(room, "interact", request));
        Assert.Throws<OperationError>(() => Apply(room, "token.pickup", new { figureId = actor.Id, tokenId = marker.Id }));
        board.Figures[1].Flags["wounded"] = true;
        Assert.Contains(marker.Id, actions.InteractionTargetIds(actor));
        Apply(room, "interact", request);
        Assert.Empty(board.Rolls);
        actor.Flags["wounded"] = true;
        Assert.DoesNotContain(marker.Id, actions.InteractionTargetIds(actor));
    }

    [Fact]
    public void MissionFigureTargetsMustBeVisibleAndOnTheBoard()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("speak", new("figure", "worker"), new("p2", null, null, null, null), null, null));
        var board = room.Board;
        var actor = board.Figures[0];
        BoardActions.AddGroup(board, room.Package.Units[0], "p1", "工人");
        var worker = board.Figures[1] = board.Figures[1] with { X = 0, Y = 1 };
        board.Story!.Groups["worker"] = worker.GroupId;
        var actions = new BoardActions(room, board, "p2", default);
        var request = new { figureId = actor.Id, target = new { kind = "figure", id = worker.Id } };

        Assert.Contains(worker.Id, actions.InteractionTargetIds(actor));
        Assert.Contains(Apply(room, "interact", request).Logs, log => log.Text == "步兵与工人互动");
        board.Story.UnrevealedReserveGroups[worker.GroupId] = [worker.Id];
        Assert.DoesNotContain(worker.Id, actions.InteractionTargetIds(actor));
        Assert.Throws<OperationError>(() => Apply(room, "interact", request));
        board.Story.UnrevealedReserveGroups.Clear();
        board.Figures[1] = worker with { X = null, Y = null };
        Assert.DoesNotContain(worker.Id, actions.InteractionTargetIds(actor));
    }

    [Fact]
    public void EveryHeroMustRecoverEquipmentEvenWhenTheirZoneWasEmpty()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("recover", new("token", "controls"), new("p2", null, null, true, null), null, null));
        var scene = Assert.Single(room.Package.Scenarios);
        var hold = new StoryEventDef("hold", "暂扣工具", null, new("manual"), "eachMatch", "manual", null, null, new("暂扣工具", null),
            [new("heroCards.hold") { Decks = ["工具牌"] }]);
        var release = new StoryEventDef("release", "取回工具", null,
            new("token") { State = "interacted", Refs = ["controls"] }, "eachMatch", null, null, null, null,
            [new("heroCards.release")]);
        var ready = new StoryEventDef("ready", "全员完成", null,
            new("figure") { State = "heroCardsReleased", Selector = new(null, null, null, null, true, "all") },
            null, null, null, null, null, []);
        scene = scene with { Script = scene.Script! with { Events = [hold, release, ready] } };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        var board = room.Board;
        BoardActions.AddGroup(board, room.Package.Units.Single(), "p2", "侦察员");
        board.Figures[1] = board.Figures[1] with { X = 1, Y = 1 };
        var first = board.Figures[0];
        var second = board.Figures[1];
        board.Story!.HeroGroups.UnionWith([first.GroupId, second.GroupId]);
        board.Story.HeroIdsByGroup.Add(first.GroupId, "mechanic");
        board.Story.HeroIdsByGroup.Add(second.GroupId, "scout");
        board.Zones.Add(new("p2-hero-mechanic", "p2", "play", "技师", "all", [new("a", "tool", true, false)]));
        board.Zones.Add(new("p2-hero-scout", "p2", "play", "侦察员", "all", []));
        new StoryEngine(room, board, 1).Trigger("hold", default);
        var target = board.Tokens[0].Id;
        new StoryEngine(room, board, 2).Interact(target, first.Id, "p2");
        new StoryEngine(room, board, 3).Interact(target, first.Id, "p2");
        Assert.Empty(board.Story.HeldHeroCards);
        Assert.DoesNotContain(board.Story.Events, e => e.Id == "ready");

        room = Restore(room);
        new StoryEngine(room, room.Board, 4).Interact(target, second.Id, "p2");
        Assert.Single(room.Board.Story!.Events, e => e.Id == "ready");
        new StoryEngine(room, room.Board, 5).Trigger("hold", default);
        Assert.Empty(room.Board.Story.ReleasedHeroGroups);
    }

    [Fact]
    public void InteractingHeroRecoversOnlyTheirOwnHeldCards()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("recover", new("token", "controls"), new("p2", null, null, true, null), null, null) { RequiresHeldCards = true });
        var scene = Assert.Single(room.Package.Scenarios);
        var hold = new StoryEventDef("hold", "暂扣工具", null, new("manual"), null, "manual", null, null, null,
            [new("heroCards.hold") { Decks = ["工具牌"] }]);
        var release = new StoryEventDef("release", "取回工具", null,
            new("token") { State = "interacted", Refs = ["controls"] }, "eachMatch", null, null, null, null,
            [new("heroCards.release")]);
        scene = scene with { Script = scene.Script! with { Events = [hold, release] } };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        var board = room.Board;
        var carrier = board.Figures[0] = board.Figures[0] with { Health = 15 };
        room = room with { Package = room.Package with
        {
            Effects = [new("kit", 1, new("card", "tool"), "passive", ["mission.start"],
                [JsonSerializer.Deserialize<EffectOp>("""{"type":"modifyStat","stat":"health","delta":3,"duration":{"type":"task"},"target":{"kind":"self"}}""", Database.Json)!])]
        } };
        board.Story!.HeroIdsByGroup.Add(carrier.GroupId, "mechanic");
        board.Zones.Add(new("p2-hero-mechanic", "p2", "play", "技师", "all",
            [new("tool-a", "tool", true, true), new("disabled-tool", "tool", true, false) { Disabled = true }]));
        board.Zones.Add(new("p2-hero-scout", "p2", "play", "侦察员", "all", [new("tool-b", "tool", true, false)]));
        new StoryEngine(room, board, 1).Trigger("hold", default);
        Assert.True(board.Zones[^2].Cards[0].Disabled);
        Assert.False(board.Zones[^2].Cards[0].FaceUp);

        room = Restore(room);
        var story = new StoryEngine(room, room.Board, 2);
        story.Interact(room.Board.Tokens[0].Id, carrier.Id, "p2");

        var restored = room.Board.Zones[^2].Cards;
        Assert.True(restored[0].FaceUp);
        Assert.False(restored[0].Disabled);
        Assert.True(restored[0].Exhausted);
        Assert.Equal(18, room.Board.Figures[0].Health);
        var stats = room.Board.Effects.Stats;
        var index = stats.FindIndex(item => item.SourceCardId == restored[0].Id);
        stats[index] = stats[index] with { SourceCardId = null };
        EffectRuntime.RestoreEquipmentSources(room, room.Board);
        EffectRuntime.RestoreEquipmentSources(room, room.Board);
        Assert.Equal(restored[0].Id, stats[index].SourceCardId);
        Assert.Equal(18, room.Board.Figures[0].Health);
        for (var i = 0; i < 3; i++)
        {
            EffectRuntime.SyncEquipment(room, room.Board, room.Board.Zones[^2], restored[0] with { FaceUp = false });
            Assert.Equal(15, room.Board.Figures[0].Health);
            EffectRuntime.SyncEquipment(room, room.Board, room.Board.Zones[^2], restored[0]);
            Assert.Equal(18, room.Board.Figures[0].Health);
        }
        Assert.False(StoryEngine.HasHeldCards(room.Board, carrier.GroupId));
        room.Board.Activation = new(carrier.GroupId, "p2", carrier.Id, 2, []);
        var payload = new { type = "interact", figureId = carrier.Id, target = new { kind = "token", id = room.Board.Tokens[0].Id } };
        Assert.Equal("没有可取回的物品", Assert.Throws<OperationError>(() => Preview(room, payload)).Message);
        Assert.Equal("没有可取回的物品", Assert.Throws<OperationError>(() => InteractInStory(room, payload)).Message);
        Assert.True(restored[1].Disabled);
        var stillHeld = Assert.Single(room.Board.Zones[^1].Cards);
        Assert.False(stillHeld.FaceUp);
        Assert.True(stillHeld.Disabled);
        Assert.Equal(stillHeld.Id, Assert.Single(room.Board.Story!.HeldHeroCards));
    }

    [Fact]
    public void HoldingSpecificCardDefinitionsDoesNotHoldTheRestOfTheirDeck()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("hold", new("token", "controls"), new("p2", null, null, true, null), null, null));
        var scene = Assert.Single(room.Package.Scenarios);
        var hold = new StoryEventDef("hold", "暂扣起始武器", null, new("manual"), null, "manual", null, null, null,
            [new("heroCards.hold") { CardDefIds = ["tool-a"] }]);
        scene = scene with { Script = scene.Script! with { Events = [hold] } };
        var tool = Assert.Single(room.Package.Cards);
        room = room with
        {
            Package = room.Package with
            {
                Scenarios = [scene],
                Cards = [tool with { Id = "tool-a" }, tool with { Id = "tool-b" }]
            }
        };
        var board = room.Board;
        var hero = board.Figures[0];
        board.Story!.HeroIdsByGroup[hero.GroupId] = "mechanic";
        board.Zones.Add(new("p2-hero-mechanic", "p2", "play", "技师", "all",
            [new("tool-a", "tool-a", true, true), new("tool-b", "tool-b", true, true)]));
        new StoryEngine(room, board, 1).Trigger("hold", default);
        Assert.True(board.Zones[^1].Cards[0].Disabled);
        Assert.False(board.Zones[^1].Cards[1].Disabled);
    }

    [Fact]
    public void InteractionDropsCarriedMarkerAtDestinationWithoutClaimingIt()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("deposit", new("token", "controls"), new("p2", null, null, null, null) { Carries = ["cargo"] }, null, null));
        var board = room.Board;
        var actor = board.Figures[0];
        var target = board.Tokens[0];
        var cargo = target with { Id = "货物", X = actor.X!.Value, Y = actor.Y!.Value };
        board.Tokens.Add(cargo);
        board.Story!.Tokens.Add(cargo.Id, new("cargo", null));
        board.Interaction.Carriers[cargo.Id] = actor.Id;
        var deposit = new StoryEventDef("deposit", "卸货", null,
            new("token") { Refs = ["controls"], State = "interacted" }, null, null, null, null, null,
            [new("token.dropOn") { Ref = "controls", Refs = ["cargo"] }]);
        var scene = Assert.Single(room.Package.Scenarios);
        scene = scene with { Script = scene.Script! with { Events = [deposit] } };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        var engine = new StoryEngine(room, board, 1);
        var context = new RuleBatchContext(room, board, "p2", engine, new(), new("卸货批次"));
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            figureId = actor.Id, target = new { kind = "token", id = target.Id }
        }, Database.Json));

        new BoardActions(room, board, "p2", input, context).Apply("interact");
        engine.CheckState(canRunEvents: true);

        Assert.Empty(board.Interaction.Carriers);
        var grounded = Assert.Single(board.Tokens, t => t.Id == cargo.Id);
        Assert.Equal((target.X, target.Y), (grounded.X, grounded.Y));
        Assert.DoesNotContain("cargo", board.Story.RemovedTokens.Keys);
    }

    [Fact]
    public void FigureDeliveryTransfersOneMarkerFromTheActorAndConsumesItFromTheRecipient()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("deliver", new("figure", "worker"), new(null, null, null, null, null) { Carries = ["controls", "spare"] }, null, null));
        var board = room.Board;
        var actor = board.Figures[0];
        BoardActions.AddGroup(board, room.Package.Units[0], "p1", "工人");
        var worker = board.Figures[1] = board.Figures[1] with { X = 0, Y = 1 };
        board.Story!.Groups["worker"] = worker.GroupId;
        var spare = board.Tokens[0] with { Id = "备用标记" };
        board.Tokens.Add(spare);
        board.Story.Tokens.Add(spare.Id, new("spare", null));
        board.Interaction.Carriers[board.Tokens[0].Id] = actor.Id;
        board.Interaction.Carriers[spare.Id] = actor.Id;
        var delivered = new StoryEventDef("deliver", "交给工人", null,
            new("all")
            {
                Conditions =
                [
                    new("figure") { State = "interacted", Selector = new("worker", null, null, null, null, null) },
                    new("token")
                    {
                        Refs = ["controls", "spare"], State = "carried", ByActor = true,
                        Nearby = new(1, new(null, "worker", null, null, null))
                    }
                ]
            }, null, null, null, null, null,
            [new("token.carry") { Refs = ["controls", "spare"] }]);
        var consumed = new StoryEventDef("consume", "工人用掉标记", null,
            new("token") { Refs = ["controls"], State = "carried", Seat = "p1" }, null, null, null, null, null,
            [new("token.consume") { Refs = ["spare", "controls"], Selector = new("worker", 1, null, null, null, null) }]);
        var scene = Assert.Single(room.Package.Scenarios);
        scene = scene with { Script = scene.Script! with { Events = [delivered, consumed] } };
        room = room with { Package = room.Package with { Scenarios = [scene] } };
        var engine = new StoryEngine(room, board, 1);
        var context = new RuleBatchContext(room, board, "p2", engine, new(), new("交付批次"));
        var input = new OperationInput(JsonSerializer.SerializeToElement(new
        {
            figureId = actor.Id, target = new { kind = "figure", id = worker.Id }
        }, Database.Json));

        new BoardActions(room, board, "p2", input, context).Apply("interact");
        engine.CheckState(canRunEvents: true);

        Assert.Equal(spare.Id, Assert.Single(board.Tokens).Id);
        Assert.Equal(actor.Id, Assert.Single(board.Interaction.Carriers).Value);
        Assert.Equal(new StoryTokenRemoval("claimed", "p1"), board.Story.RemovedTokens["controls"]);
        Assert.Equal(new[] { "deliver", "consume" }, board.Story.Events.Select(item => item.Id));
    }

    [Fact]
    public void StoryChoiceConsumesOneTokenAndDamagesOnlyTheSelectedCarrierAfterRestore()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, null));
        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p2", "助手");
        var board = room.Board;
        var first = board.Figures[0];
        var second = board.Figures[1] = board.Figures[1] with { X = 2, Y = 1 };
        var firstToken = Assert.Single(board.Tokens);
        var secondToken = firstToken with { Id = "第二枚标记" };
        var thirdToken = firstToken with { Id = "第三枚标记" };
        board.Tokens.AddRange([secondToken, thirdToken]);
        board.Story!.Tokens.Add(secondToken.Id, new("spare", null));
        board.Story.Tokens.Add(thirdToken.Id, new("other", null));
        board.Interaction.Carriers[firstToken.Id] = first.Id;
        board.Interaction.Carriers[secondToken.Id] = second.Id;
        board.Interaction.Carriers[thirdToken.Id] = second.Id;
        var scene = Assert.Single(room.Package.Scenarios);
        var script = scene.Script! with
        {
            Events =
            [
                new("detonate", "消耗标记", null, new("manual"), null, "manual", null, null, null,
                [
                    new("token.consume") { Refs = ["controls", "spare", "other"], ChooseSeat = "p1", Damage = 4 },
                    new("token.flip") { Ref = "controls" }
                ])
            ]
        };
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = script }] } };
        var hooks = new RuleHooks();
        StoryBatch.Register(hooks);
        var batch = new RuleBatch("携带者批次");
        var engine = new StoryEngine(room, board, 1);
        _ = new RuleBatchContext(room, board, "p1", engine, hooks, batch);
        engine.Trigger("detonate", default);
        var pending = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal(("p1", "story.chooseCarrier"), (pending.Seat, pending.Kind));
        Assert.Equal(new[] { first.Id, second.Id }, pending.Options.Select(option => option.Id));

        room = Restore(room);
        board = room.Board;
        var restored = new StoryEngine(room, board, 1);
        new RuleBatchContext(room, board, "p1", restored, hooks, Restore(batch)).Resolve(second.Id);

        Assert.Equal(new[] { firstToken.Id, thirdToken.Id }, board.Tokens.Select(token => token.Id));
        Assert.Equal(new StoryTokenRemoval("claimed", "p2"), board.Story!.RemovedTokens["spare"]);
        Assert.Equal(new[] { 0, 4 }, board.Figures.Select(figure => figure.Damage));
        Assert.False(board.Tokens[0].FaceUp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CarrierChoiceSkipsHiddenTokensAndAutomaticallyHandlesAtMostOneCandidate(bool hideAll)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, null));
        var board = room.Board;
        BoardActions.AddGroup(board, room.Package.Units[0], "p2", "助手");
        board.Figures[1] = board.Figures[1] with { X = 2, Y = 1 };
        var hidden = Assert.Single(board.Tokens);
        var other = hidden with { Id = "另一枚标记" };
        board.Tokens.Add(other);
        board.Story!.Tokens[hidden.Id] = new("controls", "p1");
        board.Story.Tokens.Add(other.Id, new("spare", hideAll ? "p1" : null));
        board.Interaction.Carriers[hidden.Id] = board.Figures[0].Id;
        board.Interaction.Carriers[other.Id] = board.Figures[1].Id;
        var scene = Assert.Single(room.Package.Scenarios);
        var evt = new StoryEventDef("consume", "处理携带标记", null, new("manual"), null, "manual", null, null, null,
            [new("token.consume") { Refs = ["controls", "spare"], ChooseSeat = "p2", Damage = 2 }]);
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = scene.Script! with { Events = [evt] } }] } };
        var batch = new RuleBatch("单候选批次");
        var engine = new StoryEngine(room, board, 1);
        _ = new RuleBatchContext(room, board, "p1", engine, new(), batch);

        engine.Trigger("consume", default);

        Assert.Null(batch.Choice);
        Assert.Contains(board.Tokens, token => token.Id == hidden.Id);
        Assert.Equal(hideAll ? 2 : 1, board.Tokens.Count);
        Assert.Equal(0, board.Figures[0].Damage);
        Assert.Equal(hideAll ? 0 : 2, board.Figures[1].Damage);
    }

    [Fact]
    public void DeliveredMarkersStayOnTheGroupUntilRoundEndAndDealOneCombinedDamage()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("deliver", new("figure", "worker"), new("p2", null, null, null, null) { Carries = ["controls", "spare"] }, null, null));
        var board = room.Board;
        var actor = board.Figures[0];
        var unit = room.Package.Units[0] with { Health = 12 };
        room = room with { Package = room.Package with { Units = [unit] } };
        BoardActions.AddGroup(board, unit, "p1", "工人");
        var worker = board.Figures[1] = board.Figures[1] with { X = 0, Y = 1 };
        var state = board.Story!;
        state.Groups["worker"] = worker.GroupId;
        var first = Assert.Single(board.Tokens);
        var second = first with { Id = "备用标记" };
        board.Tokens.Add(second);
        state.Tokens.Add(second.Id, new("spare", null));
        board.Interaction.Carriers[first.Id] = actor.Id;
        board.Interaction.Carriers[second.Id] = actor.Id;
        string[] refs = ["controls", "spare"];
        var attach = new StoryEventDef("deliver", "交付标记", null,
            new("figure") { State = "interacted", Selector = new("worker", null, null, null, null, null) },
            "eachMatch", null, null, null, null, [new("token.attachToGroup") { Refs = refs, GroupRef = "worker" }]);
        var settle = new StoryEventDef("settle", "结算标记", null, new("all")
        {
            Conditions = [new("round") { Timing = "end" }, new("token") { Refs = refs, GroupRef = "worker", State = "attached" }]
        }, "perRound", null, null, null, null,
            [new("token.settleGroup") { Refs = refs, GroupRef = "worker", Damage = 5 }]);
        var scene = Assert.Single(room.Package.Scenarios);
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = scene.Script! with { Events = [attach, settle] } }] } };
        for (var seq = 1; seq <= 2; seq++)
        {
            var engine = new StoryEngine(room, board, seq);
            _ = new RuleBatchContext(room, board, "p2", engine, new(), new("交付批次"));
            engine.InteractWithFigure(worker.Id, actor, "p2");
            engine.CheckState(canRunEvents: true);
            Assert.Equal(seq, state.TokenGroupAttachments.Count);
        }
        Assert.Empty(board.Tokens);
        Assert.Empty(board.Interaction.Carriers);
        Assert.Empty(state.RemovedTokens);
        Assert.Equal(2, room.View(Guid.NewGuid(), []).Groups.Single(group => group.Id == worker.GroupId).AttachedTokenCount);

        room = Restore(room);
        board = room.Board;
        var roundEnd = new StoryEngine(room, board, 3);
        _ = new RuleBatchContext(room, board, "p1", roundEnd, new(), new("轮末批次"));
        roundEnd.RunStoryTiming(RuleTiming.RoundEnd);

        Assert.Empty(board.Story!.TokenGroupAttachments);
        Assert.Equal(2, board.Story.RemovedTokens.Count);
        Assert.Equal(10, board.Figures.Single(figure => figure.Id == worker.Id).Damage);
        Assert.Equal("settle", board.Story.Events[^1].Id);
    }

    [Fact]
    public void TokenInteractionConditionChecksTheInteractingFigureAgainstNearbyHeroes()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("inspect", new("token", "controls"), null, null, null));
        var actor = room.Board.Figures[0];
        BoardActions.AddGroup(room.Board, room.Package.Units[0], "p1", "英雄");
        var hero = room.Board.Figures[1] = room.Board.Figures[1] with { X = 3, Y = 1 };
        room.Board.Story!.HeroGroups.Add(hero.GroupId);
        var scene = Assert.Single(room.Package.Scenarios);
        var evt = new StoryEventDef("notice", "发现目标", null,
            new("token")
            {
                Refs = ["controls"], State = "interacted",
                Nearby = new(1, new(null, null, null, true, null))
            }, null, null, null, null, null, []);
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = scene.Script! with { Events = [evt] } }] } };

        var farEngine = new StoryEngine(room, room.Board, 1);
        _ = new RuleBatchContext(room, room.Board, "p2", farEngine, new(), new("远处互动"));
        farEngine.Interact(room.Board.Tokens[0].Id, actor.Id, "p2");
        farEngine.CheckState(canRunEvents: true);
        Assert.Empty(room.Board.Story.Events);

        room.Board.Figures[1] = hero with { X = 0, Y = 1 };
        var nearEngine = new StoryEngine(room, room.Board, 2);
        _ = new RuleBatchContext(room, room.Board, "p2", nearEngine, new(), new("近处互动"));
        nearEngine.Interact(room.Board.Tokens[0].Id, actor.Id, "p2");
        nearEngine.CheckState(canRunEvents: true);
        Assert.Equal("notice", Assert.Single(room.Board.Story.Events).Id);
    }

    [Theory]
    [InlineData("0", 1, 2)]
    [InlineData("1", 2, 0)]
    public void MixedInteractionCostsChargeOnlyTheSelectedOptionAfterRestore(string choice, int actionsLeft, int pointsLeft)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("collect", new("token", "controls"), null, null, null) { MovementPointCost = 2 });
        var board = room.Board;
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        board.ActionState = new() { BaseActions = 2, MovementPoints = 2 };
        var batch = new RuleBatch("互动批次");
        var request = new { type = "interact", figureId = actor.Id };
        Apply(room, request.type, request, batch);
        var pending = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal(2, pending.Options.Length);
        Assert.Equal(2, board.Activation.ActionsLeft);
        Assert.Equal(2, board.ActionState.MovementPoints);

        room = Restore(room);
        Context(room, Restore(batch)).Resolve(choice);
        Assert.Equal(actionsLeft, room.Board.Activation!.ActionsLeft);
        Assert.Equal(pointsLeft, room.Board.ActionState.MovementPoints);
        Assert.Equal(2 - actionsLeft, room.Board.ActionState.ActionsByKind.GetValueOrDefault("interact"));
        Assert.Equal(choice == "0", room.Board.Map.Edges[0].Open);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void ProjectsMovementPointInteractionAfterActionsRunOut(int movementPoints, bool enabled)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("collect", new("token", "controls"), null, null, null) { MovementPointCost = 2 });
        var board = room.Board;
        var actor = board.Figures[0];
        var marker = Assert.Single(board.Tokens);
        board.Activation = new(actor.GroupId, "p2", actor.Id, 0, []);
        board.ActionState = new() { BaseActions = 2, ActionsSpent = true, MovementPoints = movementPoints };

        var option = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");

        Assert.Equal(enabled, option.Enabled);
        if (enabled)
        {
            Assert.Equal(marker.Id, Assert.Single(option.TargetIds!));
            Assert.Null(option.Reason);
        }
        else
        {
            Assert.Empty(option.TargetIds!);
            Assert.NotNull(option.Reason);
        }
    }

    [Theory]
    [InlineData(0, 1, 1, 2, false)]
    [InlineData(0, 1, 2, 2, false)]
    [InlineData(1, 1, 1, 1, false)]
    [InlineData(1, 1, 1, 2, true)]
    public void TokenInteractionChecksSameSpaceSmallFigureAndMovementPoints(int y, int width, int height,
        int movementPoints, bool allowed)
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("use-console", new("token", "controls"), new(null, null, null, null, null) { Small = true }, null, null)
            {
                RequireSameSpace = true,
                MovementPointCost = 2
            });
        var board = room.Board;
        var actor = board.Figures[0] = board.Figures[0] with { Y = y, W = width, H = height };
        var token = Assert.Single(board.Tokens);
        board.Activation = new(actor.GroupId, "p2", actor.Id, 1, []);
        board.ActionState = new() { BaseActions = 2, MovementPoints = movementPoints };

        var option = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        Assert.Equal(allowed, option.TargetIds!.Contains(token.Id));

        var request = new { type = "interact", figureId = actor.Id, target = new { kind = "token", id = token.Id } };
        if (allowed)
            Apply(room, request.type, request);
        else
            Assert.Throws<OperationError>(() => Apply(room, request.type, request));
        Assert.Equal(allowed ? 0 : movementPoints, board.ActionState.MovementPoints);
        Assert.Equal(1, board.Activation.ActionsLeft);
    }

    [Fact]
    public void LegacyPickupRequiresMovementPointsAndAllowsAFreeInteractionAfterTheyRunOut()
    {
        var room = WithMissionRules(NewRoom(surge: 1),
            new("collect", new("token", "controls"), null, null, null) { MovementPointCost = 2 });
        var scene = Assert.Single(room.Package.Scenarios);
        var freeRule = new StoryInteraction("unlock", new("door", "v:1,0"), null, null, null) { MovementPointCost = 0 };
        var script = scene.Script! with { Interactions = [.. scene.Script!.Interactions!, freeRule] };
        room = room with
        {
            Package = room.Package with
            {
                Scenarios = [scene with { Script = script }],
                Tokens = [room.Package.Tokens[0] with { Kind = "objective" }]
            }
        };
        var board = room.Board;
        var actor = board.Figures[0];
        var marker = Assert.Single(board.Tokens);
        board.Activation = new(actor.GroupId, "p2", actor.Id, 0, []);
        board.ActionState = new() { BaseActions = 2, ActionsSpent = true, MovementPoints = 1 };
        var pickup = new { type = "token.pickup", figureId = actor.Id, tokenId = marker.Id };
        var option = Assert.Single(ActionProjection.Create(room, "p2").Available, item => item.Type == "interact");
        Assert.Equal("v:1,0", Assert.Single(option.TargetIds!));
        Assert.Equal("互动还差1移动点",
            Assert.Throws<OperationError>(() => Apply(room, pickup.type, pickup)).Message);
        Assert.Equal(1, board.ActionState.MovementPoints);
        Assert.Empty(board.Interaction.Carriers);

        board.ActionState = board.ActionState with { MovementPoints = 2 };
        var pickupContext = Apply(room, pickup.type, pickup);
        ActionEngine.Drain(pickupContext, () => false, pickup.type);
        Assert.Equal(actor.Id, board.Interaction.Carriers[marker.Id]);
        Assert.Equal(0, board.ActionState.MovementPoints);
        Assert.Equal(0, board.Activation!.ActionsLeft);
        Assert.Empty(board.ActionState.ActionsByKind);

        var interaction = new { type = "interact", figureId = actor.Id };
        var freeContext = Apply(room, interaction.type, interaction);
        ActionEngine.Drain(freeContext, () => false, interaction.type);
        Assert.True(board.Map.Edges[0].Open);
        Assert.Null(board.Activation);
    }

    [Fact]
    public void MissionPickupCanExcludeActorsAlreadyCarryingAMatchingToken()
    {
        const string carriedId = "已拾取";
        var room = WithMissionRules(NewRoom(surge: 1),
            new("collect", new("token", "controls"),
                new(null, null, null, null, null) { CarriesNoneOf = ["container"] }, null, null));
        room = room with { Package = room.Package with { Tokens = [room.Package.Tokens[0] with { Kind = "objective" }] } };
        var board = room.Board;
        var actor = board.Figures[0];
        var target = Assert.Single(board.Tokens);
        BoardActions.AddGroup(board, room.Package.Units[0], "p2", "同伴");
        board.Tokens.Add(target with { Id = carriedId });
        board.Story!.Tokens.Add(carriedId, new("container", null));
        board.Interaction.Carriers[carriedId] = actor.Id;
        var actions = new BoardActions(room, board, "p2", default);
        var pickup = new { figureId = actor.Id, tokenId = target.Id };
        var interact = new { figureId = actor.Id, target = new { kind = "token", id = target.Id } };

        Assert.DoesNotContain(target.Id, actions.InteractionTargetIds(actor));
        Assert.Throws<OperationError>(() => Apply(room, "interact", interact));
        Assert.Throws<OperationError>(() => Apply(room, "token.pickup", pickup));

        var companion = board.Figures[1];
        board.Interaction.Carriers[carriedId] = companion.Id;
        Assert.Contains(target.Id, actions.InteractionTargetIds(actor));
        Apply(room, "token.pickup", pickup);
        Assert.Equal(actor.Id, board.Interaction.Carriers[target.Id]);
        Assert.Equal(companion.Id, board.Interaction.Carriers[carriedId]);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    [InlineData(0, true, false)]
    public void MissionInteractionFiltersActorByMarkerCountAndIncapacitation(
        int count, bool incapacitated, bool allowed)
    {
        var actorSelector = new StoryInteractionFigure(null, null, null, null, null)
        {
            MarkerCount = new("deliveries", Min: null, Max: 1),
            Incapacitated = false
        };
        var room = WithMissionRules(NewRoom(surge: 1),
            new("deliver", new("token", "controls"), actorSelector, null, null));
        var board = room.Board;
        var actor = board.Figures[0] with
        {
            Markers = count == 0 ? null : [new("deliveries", "交付记录", count)],
            Flags = new() { ["incapacitated"] = incapacitated }
        };
        board.Figures[0] = actor;
        var target = Assert.Single(board.Tokens);
        var actions = new BoardActions(room, board, "p2", default);
        var interact = new { figureId = actor.Id, target = new { kind = "token", id = target.Id } };

        Assert.Equal(allowed, actions.InteractionTargetIds(actor).Contains(target.Id));
        if (allowed)
            Apply(room, "interact", interact);
        else
            Assert.Throws<OperationError>(() => Apply(room, "interact", interact));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void FreeInteractionTestPassesAtZeroAndSuppliesSuccessesToRecovery(int successes)
    {
        var rule = new StoryInteraction("use-terminal", new("token", "controls"),
            null, null, new(["skill"], 0) { RetainSuccesses = false }) { MovementPointCost = 0 };
        var room = WithMissionRules(NewRoom(surge: successes), rule);
        var scene = Assert.Single(room.Package.Scenarios);
        var discard = new StoryEventDef("discard", "弃置终端", null, new("token") { Refs = ["controls"], State = "interacted" },
            null, null, null, null, null, [new("token.remove") { Ref = "controls" }]);
        var effect = new EffectDef("terminal-recovery", 1, new("scenario", room.ScenarioId), "triggered",
            [RuleTiming.InteractAfter],
            [JsonSerializer.Deserialize<EffectOp>(
                """
                {"type":"recover","resource":"strain","amount":{"ref":"interact.testSuccesses"},"target":{"kind":"self"}}
                """, Database.Json)!])
        {
            Conditions = new("compare")
            {
                Ref = "interact.targetRef", Operator = "eq", Value = JsonSerializer.SerializeToElement("controls")
            }
        };
        room = room with
        {
            Package = room.Package with
            {
                Effects = [effect],
                Scenarios = [scene with { Script = scene.Script! with { Events = [discard] } }]
            }
        };
        var board = room.Board;
        var actor = board.Figures[0] = board.Figures[0] with { Strain = 3, Damage = 1 };
        board.Story!.HeroGroups.Add(actor.GroupId);
        board.Activation = new(actor.GroupId, "p2", actor.Id, 0, []);
        board.ActionState = new() { BaseActions = 2, ActionsSpent = true };
        var target = new { kind = "token", id = Assert.Single(board.Tokens).Id };

        var request = new { figureId = actor.Id, target };
        InteractInStory(room, request);

        var test = Assert.Single(board.Rolls).Test!;
        Assert.True(test.Passed);
        Assert.Equal(successes, test.Total);
        Assert.Equal(3 - successes, board.Figures[0].Strain);
        Assert.Equal(1, board.Figures[0].Damage);
        Assert.Equal(0, board.Activation.ActionsLeft);
        Assert.Equal(0, board.ActionState.MovementPoints);
        Assert.Empty(board.Tokens);
        Assert.Throws<OperationError>(() => InteractInStory(room, request, seq: 2));
        Assert.Single(board.Rolls);

        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        var missingThreshold = rule with { Check = new(["skill"], null) };
        var invalid = WithMissionRules(NewRoom(surge: 0), missingThreshold).Package;
        Assert.Throws<InvalidDataException>(() =>
            StoryValidation.Validate(invalid, invalid.Maps.ToDictionary(map => map.Id)));
    }

    [Fact]
    public void FigureInteractionCanFilterUnitTagsAndRunAnAttributeCheck()
    {
        var selector = new StoryInteractionFigure(null, null, null, null, null) { TagsAny = ["robot", "vehicle"] };
        var rule = new StoryInteraction("inspect", new("figure", null) { Figure = selector },
            new("p2", null, null, null, null), null, new(["skill"], 1));
        var room = WithMissionRules(NewRoom(surge: 1), rule);
        var actor = room.Board.Figures[0] = room.Board.Figures[0] with { X = 0, Y = 1 };
        var robotUnit = room.Package.Units[0] with { Id = "service-unit", Notes = "robot" };
        var civilianUnit = room.Package.Units[0] with { Id = "civilian-unit", Notes = "civilian" };
        room = room with { Package = room.Package with { Units = [.. room.Package.Units, robotUnit, civilianUnit] } };
        StoryValidation.Validate(room.Package, room.Package.Maps.ToDictionary(map => map.Id));
        BoardActions.AddGroup(room.Board, robotUnit, "p1", "维修单位");
        var robot = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 1, Y = 1 };
        room.Board.Story!.Groups.Add("service", robot.GroupId);
        BoardActions.AddGroup(room.Board, civilianUnit, "p1", "民用单位");
        var civilian = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 3, Y = 1 };
        room.Board.Story.Groups.Add("civilian", civilian.GroupId);
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        room.Board.ActionState = new() { BaseActions = 2, MovementPoints = 2 };
        var actions = new BoardActions(room, room.Board, "p2", default);

        Assert.Single(MissionInteractions.ForFigure(room, room.Board, robot));
        Assert.Empty(MissionInteractions.ForFigure(room, room.Board, civilian));
        Assert.Contains(robot.Id, actions.InteractionTargetIds(actor));
        Assert.DoesNotContain(civilian.Id, actions.InteractionTargetIds(actor));
        InteractInStory(room, new { figureId = actor.Id, target = new { kind = "figure", id = robot.Id } });
        var test = Assert.Single(room.Board.Rolls).Test!;
        Assert.Equal(1, test.Required);
        Assert.True(test.Passed);
    }

    [Fact]
    public void PushingAnInteractedFigureTriggersItsActualRegionEntryAndClaim()
    {
        var interaction = new StoryInteraction("push-target", new("figure", null)
        {
            Figure = new(null, "neutral-group", null, null, null)
        }, new("p2", null, null, null, null), null, null);
        var room = WithMissionRules(NewRoom(surge: 0), interaction);
        var actor = room.Board.Figures[0];
        var targetGroup = BoardActions.AddGroup(room.Board, room.Package.Units[0], "neutral", "中立目标");
        room.Board.Story!.Groups.Add("neutral-group", targetGroup.Id);
        var target = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 1, Y = 0 };
        room.Board.Trackers.Add(new("claims", "认领数", "p1", 0));
        var scene = Assert.Single(room.Package.Scenarios);
        var selector = new FigureSelector(null, null, target.UnitDefId, "neutral", null, null);
        var entered = new StoryEventDef("claim", "目标入区", null,
            new("figure") { Selector = selector, State = "entered", RegionId = "holding-area" }, null,
            null, null, null, null, [
                new("tracker.adjust") { Id = "claims", Delta = JsonSerializer.SerializeToElement(1) },
                new("figure.evacuate") { Selector = selector, RegionId = "holding-area" }
            ]);
        var updatedScene = scene with { Script = scene.Script! with
        {
            Regions = [new("holding-area", "收容区", null, [[3, 0]], null)], Events = [entered]
        } };
        room = room with { Package = room.Package with { Scenarios = [updatedScene] } };

        var engine = new StoryEngine(room, room.Board, 1);
        engine.InteractWithFigure(target.Id, actor, "p2");
        var batch = new RuleBatch("互动推动");
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var context = new RuleBatchContext(room, room.Board, "p2", engine, hooks, batch);
        var operation = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"move","target":{"kind":"context","selector":"interact.target","objectKind":"figure"},
             "mode":"push","points":6,"destination":{"x":3,"y":0}}
            """, Database.Json)!;
        var effect = new EffectDef("push-interacted", 1, new("scenario", scene.Id), "triggered",
            [RuleTiming.InteractAfter], [operation]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p2", actor.Id);
        var state = new EffectContinuation(source, new(RuleTiming.InteractAfter, "interact", null),
            new("p2", actor.Id, Values: EffectRuntime.Fields(("interact.target", target.Id),
                ("interact.targetKind", "figure"))));
        state.Steps.Add(new(operation, null));
        var previous = room.Board with { Figures = [.. room.Board.Figures] };

        new EffectExecution(context, state).Continue();
        engine.AfterOperation(previous, "p2", movement: context.RegionMovement);
        engine.CheckState(canRunEvents: true);

        var claimed = Assert.Single(room.Board.Figures, figure => figure.Id == target.Id);
        Assert.Null(claimed.X);
        Assert.Null(claimed.Y);
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "claims").Value);
        Assert.Contains(room.Board.Story!.Events, item => item.Id == "claim");
    }

    private static RoomState WithMissionRules(RoomState room, StoryInteraction interaction)
    {
        var scene = Assert.Single(room.Package.Scenarios) with
        {
            Tokens = [new("terminal", 0, 1) { Ref = "controls" }],
            Script = new(new("工坊任务", null), [], null, null, null, [], [], null) { Interactions = [interaction] }
        };
        var story = new StoryState("工坊册", "工坊任务", 1);
        story.Tokens.Add(room.Board.Tokens[0].Id, new("controls", null));
        return room with { Package = room.Package with { Scenarios = [scene] }, Board = room.Board with { Story = story } };
    }

    [Fact]
    public void PublicInteractionEventBlocksAnotherUseOfThatTokenOnlyUntilNextRound()
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("use", new("token", "controls"), new("p2", null, null, null, null), null, null)
        {
            When = new("not") { Condition = new("event") { EventId = "used", Timing = "thisRound" } }
        });
        var scene = Assert.Single(room.Package.Scenarios);
        var item = new StoryEventDef("used", "使用装置", null,
            new("token") { State = "interacted", Refs = ["controls"], Seat = "p2" }, "perRound", null, "all", new("装置启动", null), null, []);
        room = room with { Package = room.Package with { Scenarios = [scene with { Script = scene.Script! with { Events = [item] } }] } };
        var board = room.Board;
        var actor = board.Figures[0] = board.Figures[0] with { X = 3 };
        board.Tokens[0] = board.Tokens[0] with { X = 3 };
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        var request = new { figureId = actor.Id, target = new { kind = "token", id = board.Tokens[0].Id } };
        InteractInStory(room, request);
        var before = board.Activation;
        var blocked = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.False(blocked.Enabled);
        Assert.Equal("这一轮已经用过", blocked.Reason);
        Assert.Equal(blocked.Reason, Assert.Throws<OperationError>(() => Preview(room, request)).Message);
        Assert.Equal(blocked.Reason, Assert.Throws<OperationError>(() => InteractInStory(room, request, 2)).Message);
        Assert.Equal(before, board.Activation);

        board.Round++;
        Assert.True(ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact").Enabled);
        InteractInStory(room, request, 2);
    }

    [Fact]
    public void InteractionHintsDistinguishCostsFromDistanceAndHideUnknownFaces()
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("inspect", new("token", "controls"), null, null, null)
            { MovementPointCost = 2 });
        var board = room.Board;
        var actor = board.Figures[0] = board.Figures[0] with { X = 3 };
        board.Tokens[0] = board.Tokens[0] with { X = 3 };
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        var cost = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.Equal("blocked", cost.ReasonKind);
        Assert.Equal("互动还差 2 个移动点", cost.Reason);

        board.Tokens[0] = board.Tokens[0] with { X = 1 };
        var far = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.Equal("range", far.ReasonKind);
        Assert.Contains("终端", far.Reason);
        board.Tokens[0] = board.Tokens[0] with { FaceUp = false };
        var hidden = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.Equal("最近的暗面标记相距2格，先靠近", hidden.Reason);
        board.Tokens[0] = board.Tokens[0] with { X = 3 };
        var adjacent = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.Equal("blocked", adjacent.ReasonKind);
        Assert.Equal("当前棋子不符合互动条件", adjacent.Reason);
    }

    [Theory]
    [InlineData(2, 3, null, "装置相距2格")]
    [InlineData(3, 2, null, "物资箱相距2格")]
    [InlineData(2, 3, "p1", "物资箱相距3格")]
    public void InteractionHintUsesNearestVisibleObject(int markerX, int crateX, string? audience, string expected)
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("inspect", new("token", "controls"), null, null, null)
            { RequireAdjacent = true });
        room = room with { Package = room.Package with
        {
            Tokens = [.. room.Package.Tokens, new("crate", "物资箱", null, null) { Kind = "crate" }]
        } };
        var board = room.Board;
        board.Map = board.Map with { Edges = [] };
        board.Groups[0] = board.Groups[0] with { HeroId = "worker" };
        board.Zones.Add(new("supply-deck", "p2", "deck", "补给", "none", [new("item", "tool", false, false)]));
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        board.Tokens[0] = board.Tokens[0] with { X = markerX, FaceUp = false, PublicKind = "装置" };
        board.Story!.Tokens[board.Tokens[0].Id] = new("controls", audience);
        board.Tokens.Add(new("box", "crate", "物资箱", null, crateX, 0, true, null));

        var button = Assert.Single(ActionProjection.Create(room, "p2").Available, a => a.Type == "interact");
        Assert.Equal("range", button.ReasonKind);
        Assert.Equal($"最近的{expected}，先靠近", button.Reason);
    }

    [Fact]
    public void InteractionTargetIdsUseTheSameDoorAndRangeRules()
    {
        var room = NewRoom(surge: 1);
        var figure = room.Board.Figures[0];
        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.Equal(new[] { "v:1,0", room.Board.Tokens[0].Id }, actions.InteractionTargetIds(figure));
        room.Board.DoorObjects["v:1,0"] = new("门实例", null, 0, true);
        Assert.Equal(room.Board.Tokens[0].Id, Assert.Single(actions.InteractionTargetIds(figure)));
        room.Board.Figures[0] = figure = figure with { X = 3 };
        Assert.Empty(actions.InteractionTargetIds(figure));
    }

    [Fact]
    public void SingleInteractionsTellThePlayerWhatTheyDoAndCost()
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("use", new("token", "controls"), null, null, null)
            { MovementPointCost = 0 });
        var actor = room.Board.Figures[0];
        var tokenId = Assert.Single(room.Board.Tokens).Id;
        room.Board.ActionState = room.Board.ActionState with { MovementPoints = 2 };

        Assert.Equal("互动：终端（不花行动）", Labels(room)![tokenId]);
        Assert.StartsWith("打开", Labels(room)!["v:1,0"]);

        SetRules(new StoryInteraction("leave", new("token", "controls"), null, null, null) { Label = "撤离", MovementPointCost = 1 });
        Assert.Equal("撤离（1 移动点）", Labels(room)![tokenId]);
        SetRules(new StoryInteraction("leave", new("token", "controls"), null, null, null) { Label = "撤离（1 移动点）", MovementPointCost = 1 });
        Assert.Equal("撤离（1 移动点）", Labels(room)![tokenId]);
        // 付不起的不列，也就没有名字。
        SetRules(new StoryInteraction("leave", new("token", "controls"), null, null, null) { Label = "撤离", MovementPointCost = 3 });
        Assert.DoesNotContain(tokenId, Labels(room)!.Keys);

        // 有得选时照旧弹待选。
        SetRules(new StoryInteraction("leave", new("token", "controls"), null, null, null) { Label = "撤离" },
            new StoryInteraction("break", new("token", "controls"), null, null, null) { Label = "破坏" });
        Assert.DoesNotContain(tokenId, Labels(room)!.Keys);
        Assert.Contains(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));

        // 英雄方看不到正面，名字会说出它是什么。
        SetRules(new StoryInteraction("leave", new("token", "controls"), null, null, null) { Label = "拆除陷阱" });
        room.Board.Tokens[0] = room.Board.Tokens[0] with { FaceUp = false };
        Assert.Contains(tokenId, new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor));
        Assert.DoesNotContain(tokenId, Labels(room)!.Keys);

        void SetRules(params StoryInteraction[] rules)
        {
            var scene = room.Package.Scenarios[0];
            room = room with { Package = room.Package with
                { Scenarios = [scene with { Script = scene.Script! with { Interactions = rules } }] } };
        }
    }

    private static Dictionary<string, string>? Labels(RoomState room)
    {
        new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(room.Board.Figures[0], out _, out var labels);
        return labels;
    }

    [Fact]
    public void CampaignTokensNothingWaitsForAreNotOffered()
    {
        var room = WithMissionRules(NewRoom(surge: 1), new("other", new("token", "elsewhere"), null, null, null));
        room = room with { Package = room.Package with { Effects = [] } };
        var actor = room.Board.Figures[0];
        var token = Assert.Single(room.Board.Tokens);
        var request = new { figureId = actor.Id, target = new { kind = "token", id = token.Id } };

        Assert.DoesNotContain(token.Id, Targets());
        Assert.Contains("可以互动", Assert.Throws<OperationError>(() => Apply(room, "interact", request)).Message);

        // 剧情等着英雄方互动，就列。只等另一方的不列。
        SetEvent("p2");
        Assert.Contains(token.Id, Targets());
        SetEvent("p1");
        Assert.DoesNotContain(token.Id, Targets());

        // 任务效果按目标编号触发的也列，点了别的标记的不列。
        SetEffect("""{"type":"compare","ref":"interact.targetRef","operator":"in","value":["controls"]}""");
        Assert.Contains(token.Id, Targets());
        SetEffect("""{"type":"compare","ref":"interact.targetRef","operator":"in","value":["elsewhere"]}""");
        Assert.DoesNotContain(token.Id, Targets());
        SetEffect("""{"type":"all","all":[{"type":"compare","ref":"interact.ruleId","operator":"eq","value":"other"}]}""");
        Assert.DoesNotContain(token.Id, Targets());

        // 任务里有能互动的标记时，看不到正面的照列，不漏出哪一枚是空的。
        room.Board.Tokens[0] = token with { FaceUp = false };
        Assert.Contains(token.Id, Targets());

        // 玩家自己放的标记没有定义，不过滤。
        room.Board.Tokens[0] = token with { DefId = null };
        Assert.Contains(token.Id, Targets());

        string[] Targets() => new BoardActions(room, room.Board, "p2", default).InteractionTargetIds(actor);

        void SetEvent(string seat)
        {
            var scene = room.Package.Scenarios[0];
            var item = new StoryEventDef("used", "used", "用过", new("token")
                { State = "interacted", Refs = ["controls"], Seat = seat }, null, null, null, new("used", "用过"), null, []);
            room = room with { Package = room.Package with
                { Scenarios = [scene with { Script = scene.Script! with { Events = [item] } }] } };
        }

        void SetEffect(string condition)
        {
            var effect = new EffectDef("answer", 1, new("scenario", room.ScenarioId!), "triggered", [RuleTiming.InteractAfter], [])
                { Conditions = JsonSerializer.Deserialize<ConditionExpr>(condition, Database.Json) };
            room = room with { Package = room.Package with { Effects = [effect] } };
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(7, true)]
    public void EffectInteractionChecksAndPaysMovementPointCost(int movementPoints, bool affordable)
    {
        var interaction = new StoryInteraction("paid-terminal", new("token", "controls"),
            new("p2", null, null, null, null), null, null) { MovementPointCost = 7 };
        var room = WithMissionRules(NewRoom(surge: 0), interaction);
        var actor = room.Board.Figures[0];
        room.Board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []);
        room.Board.ActionState = new() { BaseActions = 2, MovementPoints = movementPoints };
        var effect = new EffectDef("paid-interaction", 1, new("unit", actor.UnitDefId), "triggered",
            [RuleTiming.ActivationStart], [new("interact")
            {
                Arguments = new()
                {
                    ["target"] = JsonSerializer.SerializeToElement(new
                    {
                        kind = "range", objectKind = "token", range = 1, anchor = "source.figure"
                    })
                }
            }]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p2", actor.Id);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "paid", null),
            new("p2", actor.Id, Values: EffectRuntime.Fields(("activation.figure", actor.Id))));
        state.Steps.Add(new(effect.Operations[0], null));
        var batch = new RuleBatch("paid-interaction");
        var context = Context(room, batch);

        if (!affordable)
            Assert.Equal("互动还差6移动点", Assert.Throws<OperationError>(() =>
                new EffectExecution(context, state).Continue()).Message);
        else
        {
            new EffectExecution(context, state).Continue();
            context.Drain();
        }

        Assert.Equal(affordable ? 0 : movementPoints, room.Board.ActionState.MovementPoints);
    }

    [Theory]
    [InlineData("entrance")]
    [InlineData("deployment-green")]
    public void PlacementMarkersAreExcludedFromInteraction(string definitionId)
    {
        var room = NewRoom(surge: 1);
        var figure = room.Board.Figures[0];
        var terminal = room.Board.Tokens[0];
        var marker = terminal with { Id = "布点标记", DefId = definitionId };
        room.Board.Tokens.Add(marker);

        var actions = new BoardActions(room, room.Board, "p2", default);
        Assert.Equal(new[] { "v:1,0", terminal.Id }, actions.InteractionTargetIds(figure));
        var request = new { figureId = figure.Id, target = new { kind = "token", id = marker.Id } };
        Assert.Equal("目标不在互动范围内或当前不能互动",
            Assert.Throws<OperationError>(() => Apply(room, "interact", request)).Message);
    }

    [Fact]
    public void CarriedTokenFollowsAndDefeatedLargeFigureOffersItsOldCells()
    {
        var room = NewRoom(surge: 1);
        var figure = room.Board.Figures[0] = room.Board.Figures[0] with { W = 2 };
        var token = room.Board.Tokens[0];
        var request = new { figureId = figure.Id, tokenId = token.Id };
        Apply(room, "token.pickup", request);
        Assert.Equal(figure.Id, room.Board.Interaction.Carriers[token.Id]);
        Assert.Equal(figure.Id, Assert.Single(room.View(Guid.NewGuid(), []).Tokens).CarrierFigureId);
        Assert.Equal("任务标记已被携带", Assert.Throws<OperationError>(() => Apply(room, "token.pickup", request)).Message);

        var beforeDefeat = Restore(room);
        room.Board.Figures[0] = figure with { X = 1 };
        BoardActions.FollowObjectiveTokens(room.Board);
        Assert.Equal(1, room.Board.Tokens[0].X);
        room.Board.Figures[0] = figure with { X = null, Y = null, Defeated = true };
        var batch = new RuleBatch("击败批次");
        var context = Context(beforeDefeat, batch, room.Board);
        context.Enqueue(RuleTiming.FigureDefeated, figure.Id,
            JsonSerializer.SerializeToElement(new
            {
                figureId = figure.Id,
                tokenDropOrigin = new Cell(1, 0)
            }, Database.Json));
        context.Drain();

        var pending = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", pending.Seat);
        Assert.Equal(2, pending.Options.Length);
        var later = Restore(room);
        var restartedBatch = Restore(batch);
        Context(later, restartedBatch).Resolve(pending.Options[1].Id);
        Assert.Empty(later.Board.Interaction.Carriers);
        Assert.Equal(2, later.Board.Tokens[0].X);
        Assert.Equal(figure.Id, beforeDefeat.Board.Interaction.Carriers[token.Id]);
    }

    [Fact]
    public void ARedeployedFigureCanPickUpTokenDroppedByItsRemovedPredecessor()
    {
        var room = NewRoom(surge: 1);
        var tokenDef = room.Package.Tokens[0] with { Kind = "objective" };
        room = room with { Package = room.Package with { Tokens = [tokenDef] } };
        var oldGroup = room.Board.Groups[0];
        var oldFigure = room.Board.Figures[0] = room.Board.Figures[0] with { X = 1, Y = 0 };
        var token = room.Board.Tokens[0] with { DefId = tokenDef.Id, X = 1, Y = 0 };
        room.Board.Tokens[0] = token;

        Apply(room, "token.pickup", new { figureId = oldFigure.Id, tokenId = token.Id });
        var beforeRemoval = Restore(room);
        Apply(room, "group.remove", new { groupId = oldGroup.Id });
        var replacement = BoardActions.AddGroup(room.Board, room.Package.Units[0], "p2", "重装兵");
        var replacementFigure = room.Board.Figures[^1] = room.Board.Figures[^1] with { X = 1, Y = 0 };

        Apply(room, "token.pickup", new { figureId = replacementFigure.Id, tokenId = token.Id });

        Assert.Equal(replacementFigure.Id, room.Board.Interaction.Carriers[token.Id]);
        var undone = Restore(beforeRemoval);
        Assert.Equal(oldFigure.Id, undone.Board.Interaction.Carriers[token.Id]);
    }

    [Fact]
    public void CarriedTokenDropsOnlyForOneDamagePaymentThatMeetsItsThreshold()
    {
        var room = NewRoom(surge: 1);
        var unit = room.Package.Units[0] with { Health = 12 };
        var token = room.Board.Tokens[0];
        var cargo = room.Package.Tokens[0] with { Kind = "objective", DropOnDamage = 3 };
        var badge = new TokenDef("badge", "徽章", null, null) { Kind = "objective" };
        var badgeToken = token with { Id = "徽章实例", DefId = badge.Id, Label = badge.Name };
        room.Board.Tokens.Add(badgeToken);
        room = room with { Package = room.Package with { Units = [unit], Tokens = [cargo, badge] } };
        var carrier = room.Board.Figures[0];
        Apply(room, "token.pickup", new { figureId = carrier.Id, tokenId = token.Id });
        Apply(room, "token.pickup", new { figureId = carrier.Id, tokenId = badgeToken.Id });

        var first = Context(room, new("两次小伤害"));
        FigureDamage.ApplyDamage(first, carrier.Id, 2);
        FigureDamage.ApplyDamage(first, carrier.Id, 2);
        first.Drain();
        Assert.Equal(carrier.Id, room.Board.Interaction.Carriers[token.Id]);

        var second = Context(room, new("达到门槛"));
        FigureDamage.ApplyDamage(second, carrier.Id, 3);
        second.Drain();
        Assert.False(room.Board.Interaction.Carriers.ContainsKey(token.Id));
        Assert.Equal(carrier.Id, room.Board.Interaction.Carriers[badgeToken.Id]);
        Assert.Equal((carrier.X, carrier.Y), (room.Board.Tokens[0].X, room.Board.Tokens[0].Y));
        Assert.Equal(7, room.Board.Figures[0].Damage);
    }

    [Fact]
    public void DamageDropChoiceUsesHitCellsAndSurvivesRestart()
    {
        var room = NewRoom(surge: 1);
        var cargo = room.Package.Tokens[0] with { Kind = "objective", DropOnDamage = 3 };
        room = room with { Package = room.Package with { Tokens = [cargo] } };
        var figure = room.Board.Figures[0] = room.Board.Figures[0] with { W = 2 };
        var token = room.Board.Tokens[0];
        Apply(room, "token.pickup", new { figureId = figure.Id, tokenId = token.Id });
        var batch = new RuleBatch("掉落批次");
        var context = Context(room, batch);
        FigureDamage.ApplyDamage(context, figure.Id, 3);
        room.Board.Figures[0] = room.Board.Figures[0] with { X = 2 };
        context.Drain();

        var pending = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", pending.Seat);
        Assert.Equal(2, pending.Options.Length);
        var restarted = Restore(room);
        Context(restarted, Restore(batch)).Resolve(pending.Options[1].Id);
        Assert.Empty(restarted.Board.Interaction.Carriers);
        Assert.Equal(1, restarted.Board.Tokens[0].X);
    }

    [Theory]
    [InlineData("objective", null)]
    [InlineData("terminal", null)]
    [InlineData("objective", false)]
    [InlineData("terminal", false)]
    public void CarriedTokenRejectsVoluntaryDropAndStillDropsOnDefeat(string kind, bool? allowed)
    {
        var room = NewRoom(surge: 1);
        var cargo = room.Package.Tokens[0] with { Kind = kind, AllowVoluntaryDrop = allowed };
        room = room with { Package = room.Package with { Tokens = [cargo] } };
        var carrier = room.Board.Figures[0];
        var token = room.Board.Tokens[0];
        var request = new { figureId = carrier.Id, tokenId = token.Id };
        Apply(room, "token.pickup", request);

        Assert.Equal("该任务标记不能主动放下",
            Assert.Throws<OperationError>(() => Apply(room, "token.drop", request)).Message);
        Assert.Equal(carrier.Id, room.Board.Interaction.Carriers[token.Id]);

        var context = Context(room, new("击败批次"));
        FigureDamage.ApplyDamage(context, carrier.Id, 99);
        context.Drain();

        Assert.Empty(room.Board.Interaction.Carriers);
        Assert.Equal((carrier.X, carrier.Y), (room.Board.Tokens[0].X, room.Board.Tokens[0].Y));
    }

    [Fact]
    public void DropChecksCarrierAndOccupiedCell()
    {
        var room = NewRoom(surge: 1);
        var cargo = room.Package.Tokens[0] with { Kind = "objective", AllowVoluntaryDrop = true };
        room = room with { Package = room.Package with { Tokens = [cargo] } };
        var figure = room.Board.Figures[0] = room.Board.Figures[0] with { W = 2 };
        var token = room.Board.Tokens[0];
        var request = new { figureId = figure.Id, tokenId = token.Id, x = 1, y = 0 };

        Assert.Equal("该棋子没有携带任务标记",
            Assert.Throws<OperationError>(() => Apply(room, "token.drop", request)).Message);
        Apply(room, "token.pickup", request);
        Assert.Equal("请选择携带者占据的一格",
            Assert.Throws<OperationError>(() => Apply(room, "token.drop", request with { x = 2 })).Message);
        Assert.Equal(figure.Id, room.Board.Interaction.Carriers[token.Id]);

        var result = Apply(room, "token.drop", request);
        Assert.Empty(room.Board.Interaction.Carriers);
        Assert.Equal((1, 0), (room.Board.Tokens[0].X, room.Board.Tokens[0].Y));
        Assert.Contains(result.Logs, entry => entry.Type == "token.drop");
    }

    [Fact]
    public void TaskExhaustionSurvivesReadyAndIsClearedAtTaskEnd()
    {
        var room = NewRoom(surge: 1);
        var zone = room.Board.Zones.Single(item => item.Id == "p2-play");
        zone.Cards.Add(new("工具实例", "tool", true, false));
        var request = new { cardId = "工具实例", forTask = true };
        Apply(room, "card.exhaust", request);
        var restarted = Restore(room);
        Assert.Equal("这张牌本任务已耗用",
            Assert.Throws<OperationError>(() => Apply(restarted, "card.exhaust", request)).Message);
        CampaignCards.ReadyAtStatus(restarted.Board);
        Assert.Contains("工具实例", restarted.Board.Interaction.ExhaustedCardIds);

        var batch = new RuleBatch("任务结束");
        var context = Context(restarted, batch);
        context.Enqueue(RuleTiming.MissionEnd, "任务");
        context.Drain();
        Assert.Empty(restarted.Board.Interaction.ExhaustedCardIds);
        Apply(restarted, "card.exhaust", request);

        var old = JsonSerializer.SerializeToNode(room, Database.Json)!.AsObject();
        old["board"]!.AsObject().Remove("interaction");
        var migrated = old.Deserialize<RoomState>(Database.Json)!;
        Assert.Empty(migrated.Board.Interaction.Carriers);
        Assert.Empty(migrated.Board.Interaction.ExhaustedCardIds);
    }

    private static RuleBatchContext Apply(RoomState room, string operation, object payload, RuleBatch? batch = null)
    {
        var context = Context(room, batch ?? new RuleBatch("操作"));
        var input = new OperationInput(JsonSerializer.SerializeToElement(payload, Database.Json));
        new BoardActions(room, room.Board, "p2", input, context).Apply(operation);
        return context;
    }

    private static RuleBatchContext Context(RoomState room, RuleBatch batch, BoardState? board = null, string seat = "p2")
    {
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        return new(room, board ?? room.Board, seat, null, hooks, batch);
    }

    private static T Restore<T>(T state) => JsonSerializer.Deserialize<T>(
        JsonSerializer.SerializeToUtf8Bytes(state, Database.Json), Database.Json)!;

    [Fact]
    public async Task EntryMarkerDefinitionRejectsInvalidSeatCostAndBlankAttribute()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var marker = new TokenDef("rubble", "碎石", null, null);
        PackageDef WithCost(TokenEntryCost cost) =>
            demo with { Tokens = [.. demo.Tokens, marker with { EntryCost = cost }] };

        PackageValidation.Validate(WithCost(new("p1", 3, null)));
        foreach (var invalid in new TokenEntryCost[] { new("p3", 1, null), new("p2", 0, null), new("p1", 1, " ") })
            Assert.Contains("入格费用", Assert.Throws<InvalidDataException>(() =>
                PackageValidation.Validate(WithCost(invalid))).Message);
    }

    [Fact]
    public void EntryMarkerChargesNewCellsButNotForcedStepsOrCountingSpaces()
    {
        var room = WithEntryMarkers(0);
        var board = room.Board;
        var actor = board.Figures[0];
        Assert.Equal(1, ActionEngine.Movement(room, board, actor, voluntary: false)
            .ValidatePath([new(1, 0)], 1).Cost);
        Assert.Equal(1, ActionEngine.Movement(room, board, actor).ValidatePath([new(1, 0)], 1, countSpaces: true).Cost);
        var large = actor with { W = 1, H = 2 };
        var move = ActionEngine.Movement(room, board, large);
        Assert.Equal(4, move.ValidateRotation([new(0, 0), new(1, 0)], 4).Cost);
        Assert.False(move.ValidateRotation([new(0, 0), new(1, 0)], 3).IsLegal);
        Assert.Equal(4, move.ValidatePath([new(1, 0)], 4).Cost);
        Assert.Equal(5, move.ValidatePath([new(1, 0), new(2, 0)], 5).Cost);
    }

    private static RoomState WithEntryMarkers(int successes)
    {
        var room = WithMissionRules(NewRoom(successes),
            new("inspect", new("token", "controls"), null, null, null));
        var board = room.Board;
        board.Map = board.Map with { Edges = [] };
        var actor = board.Figures[0];
        board.Activation = new(actor.GroupId, "p2", actor.Id, 2, []) { Id = "first" };
        board.Tokens.Add(new("东格", "rubble", "碎石", null, 1, 0, true, null));
        board.Tokens.Add(new("南格", "rubble", "碎石", null, 1, 1, true, null));
        var marker = new TokenDef("rubble", "碎石", null, null)
        {
            EntryCost = new("p2", 4, "skill"), BlocksSight = true, BlocksDistance = true
        };
        return room with { Package = room.Package with { Tokens = [.. room.Package.Tokens, marker] } };
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(2, 2)]
    [InlineData(5, 0)]
    public void EntryMarkerDiscountAppliesPerStepAndOnlyForThisActivation(int successes, int points)
    {
        var room = WithEntryMarkers(successes);
        var board = room.Board;
        var actor = board.Figures[0];
        var check = new { type = "interact", figureId = actor.Id, target = new { kind = "figure", id = actor.Id } };
        var before = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "interact");
        Assert.Contains(actor.Id, before.TargetIds!);
        Assert.Contains("碎石", before.TargetLabels![actor.Id]);
        Assert.False(ActionEngine.Movement(room, board, actor).ValidatePath([new(1, 0)], 3).IsLegal);

        InteractInStory(room, check);

        Assert.Equal(successes, Assert.Single(board.Rolls).Test!.Total);
        Assert.Equal(2, board.Activation!.ActionsLeft);
        Assert.Equal(0, board.ActionState.MovementPoints);
        Assert.Throws<OperationError>(() => InteractInStory(room, check));
        var engine = ActionEngine.Movement(room, board, actor);
        var path = engine.ValidatePath([new(1, 0), new(1, 1), new(2, 1)], 20);
        Assert.Equal(2 * points + 1, path.Cost);
        Assert.Equal(points, engine.Reach(points).Single(c => c.Cell == new Cell(1, 0)).Cost);
        var move = ActionProjection.Create(room, "p2").Available.Single(a => a.Type == "figure.move");
        Assert.Equal(points == 0, move.Enabled);
        if (points == 0)
            Assert.Contains(move.CellOptions!, cell => cell is [1, 0]);

        var saved = JsonSerializer.Serialize(board.ActionState, Database.Json);
        board.ActionState = JsonSerializer.Deserialize<ActivationState>(saved, Database.Json)!;
        Assert.Equal(points, ActionEngine.Movement(room, board, actor).ValidatePath([new(1, 0)], 4).Cost);
        board.ActionState = new();
        board.Activation = board.Activation with { Id = "second" };
        Assert.Equal(4, ActionEngine.Movement(room, board, actor).ValidatePath([new(1, 0)], 4).Cost);
        Assert.Contains(actor.Id, new BoardActions(room, board, "p2", default).InteractionTargetIds(actor));
    }

    [Fact]
    public void EntryMarkerCanBeAnEndpointButNotATransitForMeasurement()
    {
        var room = WithEntryMarkers(0);
        var board = room.Board;
        var origin = MeasureTarget.At(new(0, 0));
        var middle = MeasureTarget.At(new(1, 0));
        var beyond = MeasureTarget.At(new(2, 0));
        var geometry = TableGeometry.For(board, room.Package);
        Assert.Equal(1, geometry.Distance(origin, middle));
        Assert.Equal(1, geometry.Distance(middle, beyond));
        Assert.True(geometry.HasSight(origin, middle));
        Assert.Null(geometry.Distance(origin, beyond));
        Assert.False(geometry.HasSight(origin, beyond));
        var actor = board.Figures[0];
        board.Figures[0] = actor with { Owner = "p1" };
        Assert.Equal(1, ActionEngine.Movement(room, board, board.Figures[0]).ValidatePath([new(1, 0)], 1).Cost);
        board.Tokens[1] = board.Tokens[1] with { FaceUp = false };
        board.Interaction.Carriers[board.Tokens[2].Id] = actor.Id;
        geometry = TableGeometry.For(board, room.Package);
        Assert.Equal(2, geometry.Distance(origin, beyond));
        Assert.True(geometry.HasSight(origin, beyond));
        board.Figures[0] = actor;
        Assert.Equal(1, ActionEngine.Movement(room, board, actor).ValidatePath([new(1, 0)], 1).Cost);
        Assert.DoesNotContain(actor.Id, new BoardActions(room, board, "p2", default).InteractionTargetIds(actor));
    }

    private static RoomState NewRoom(int surge)
    {
        var die = new DieDef("test-die", "检定骰", "灰", "attack", [new(0, surge, 0, 0, 0, 0, null)]);
        var unit = new UnitDef("soldier", "步兵", null, null, 1, new(1, 1), 5, 3, 3, [], new("melee", []), [], 0, null)
        {
            Attributes = new() { ["skill"] = ["test-die"] }
        };
        var map = new MapDef("workshop", "工坊", 4, 2, ["....", "...."], [new("v:1,0", "door", false)], null);
        var scene = new ScenarioDef("switch", "开关", map.Id, [], [], null);
        var check = new EffectDef("unlock-switch", 1, new("scenario", scene.Id), "activated", [RuleTiming.AfterAction],
            [new("test") { Arguments = new()
            {
                ["attribute"] = JsonSerializer.SerializeToElement("skill"),
                ["difficulty"] = JsonSerializer.SerializeToElement(2)
            } }])
        {
            Target = new("target") { Selector = "terminal" }
        };
        var package = new PackageDef("workshop", "工坊", 1, null, [die], [], [unit],
            [new("tool", "工具", "工具牌", null, null, null, null)], [new("terminal", "终端", null, null)], [map], [scene])
        {
            Effects = [check]
        };
        var room = RoomState.Create(new("工坊", "campaign", package.Id, scene.Id), package, scene, "ABC", null);
        BoardActions.AddGroup(room.Board, unit, "p2", "步兵");
        room.Board.Figures[0] = room.Board.Figures[0] with { X = 0, Y = 0 };
        room.Board.Tokens.Add(new("终端实例", "terminal", "终端", null, 0, 1, true, null));
        return room;
    }
}

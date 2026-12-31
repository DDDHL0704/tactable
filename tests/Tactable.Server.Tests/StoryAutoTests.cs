using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class StoryAutoTests
{
    [Fact]
    public async Task ManualRoundEndSurvivesAdvanceAndCanRepeatOnConsecutiveRounds()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"patrol","mode":"manual","repeat":"perRound","hint":{"text":"安排巡逻"},
               "when":{"type":"round","timing":"end","rounds":[1,2]}},
              {"id":"signal","mode":"manual","hint":{"text":"发送信号"},
               "when":{"type":"round","timing":"end","rounds":[1,2]}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var initial = await officer.Join(room, "守卫", "p1", token);
        Assert.Empty(initial.Story!.Pending!);

        for (var round = 1; round <= 3; round++)
        {
            await hero.Apply(new { type = "round.end" }, token);
            var next = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal(round + 1, next.Round);
            Assert.Null((await hero.View(v => v.Round == next.Round, token)).Story!.Pending);
            if (round == 1)
            {
                Assert.Contains(next.Story!.Pending!, p => p.Id == "signal");
                next = await officer.Apply(new { type = "story.trigger", eventId = "signal" }, token);
            }
            if (round <= 2)
            {
                Assert.Equal("patrol", Assert.Single(next.Story!.Pending!).Id);
                next = await officer.Apply(new { type = "story.trigger", eventId = "patrol" }, token);
            }
            Assert.Empty(next.Story!.Pending!);
        }
    }

    [Fact]
    public async Task ManualStatusAndNextRoundStartRemainAvailableAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
                [
                  {"id":"count","mode":"manual","hint":{"text":"清点"},
                   "when":{"type":"timing","timing":"round.status"}},
                  {"id":"signal","mode":"manual","hint":{"text":"发信号"},
                   "when":{"type":"round","timing":"start","rounds":[2]}}
                ]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            await hero.Connect(room, "运输队", token);
            await officer.Join(room, "守卫", "p1", token);
            var status = await officer.Apply(new { type = "round.end" }, token);
            Assert.Equal("count", Assert.Single(status.Story!.Pending!).Id);
            await officer.Apply(new { type = "round.statusDone" }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, officerId);
        var restored = await rejoined.Connect(room, "守卫", token);
        Assert.Equal(["count", "signal"], restored.Story!.Pending!.Select(item => item.Id));
        var confirmed = await rejoined.Apply(new { type = "story.trigger", eventId = "count" }, token);
        Assert.Equal("signal", Assert.Single(confirmed.Story!.Pending!).Id);
    }

    [Fact]
    public async Task RelativeRoundUsesLastEventRoundAndEndsOnlyAtConfiguredTiming()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"signal","name":"哨兵发信号","mode":"manual","repeat":"perRound","when":{"type":"manual"},"hint":{"text":"哨兵可以发信号"}},
              {"id":"mark","name":"登记信号",
                "when":{"type":"round","timing":"end","eventId":"signal","roundOffset":0}}
            ]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"supplies-arrive","winner":"p2","story":{"text":"补给到了"},
              "when":{"type":"round","timing":"end","eventId":"signal","roundOffset":3}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);

        async Task<TableView> FinishRound()
        {
            var status = await hero.Apply(new { type = "round.end" }, token);
            Assert.Null(status.Story!.Result);
            return await officer.Apply(new { type = "round.statusDone" }, token);
        }

        var secondRound = await FinishRound();
        Assert.DoesNotContain(secondRound.Story!.Events, entry => entry.Id == "mark");
        await officer.Apply(new { type = "story.trigger", eventId = "signal" }, token);
        var thirdRound = await FinishRound();
        Assert.Contains(thirdRound.Story!.Events, entry => entry.Id == "mark");
        await officer.Apply(new { type = "story.trigger", eventId = "signal" }, token);
        for (var round = 3; round < 6; round++)
        {
            var advanced = await FinishRound();
            Assert.Equal(round + 1, advanced.Round);
            Assert.Null(advanced.Story!.Result);
        }

        var finished = await FinishRound();
        Assert.Equal(6, finished.Round);
        Assert.Equal("supplies-arrive", finished.Story!.Result!.Id);
    }

    [Theory]
    [InlineData("""{"type":"round","timing":"end","roundOffset":3}""")]
    [InlineData("""{"type":"round","timing":"end","eventId":"unknown","roundOffset":3}""")]
    [InlineData("""{"type":"round","timing":"end","eventId":"signal","roundOffset":-1}""")]
    [InlineData("""{"type":"round","timing":"end","eventId":"signal","roundOffset":3,"rounds":[2]}""")]
    public async Task ImportRejectsInvalidRelativeRound(string condition)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [{"id":"signal","name":"哨兵发信号","mode":"manual","when":{"type":"manual"},"hint":{"text":"哨兵可以发信号"}}]
            """);
        script["results"]![0]!["when"] = JsonNode.Parse(condition);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, imported.StatusCode);
        Assert.Contains("结果 done 无效", await imported.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MissionLayerPrecedesSeatsAndResultStopsNormalHooks()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"opening","name":"步兵就位","when":{"type":"timing","timing":"round.start"}},
              {"id":"status","name":"清点补给箱","when":{"type":"timing","timing":"round.status"}},
              {"id":"end","name":"清点完毕","when":{"type":"round","timing":"end","rounds":[1]},
                "actions":[{"type":"tracker.set","id":"threat","value":2},{"type":"tracker.set","id":"threat","value":9}]}
            ]
            """);
        script["results"] = JsonNode.Parse("""
            [
              {"id":"priority","when":{"type":"all","conditions":[{"type":"round","timing":"end","rounds":[1]},
                {"type":"tracker","id":"threat","op":"eq","value":2}]},"winner":"p2","story":{"text":"补给已送达"},
                "rewards":[{"seat":"p2","kind":"value","name":"资金","amount":10,"unit":"perTrackerStep","trackerId":"threat","step":1}]},
              {"id":"second","when":{"type":"tracker","id":"threat","op":"eq","value":2},"winner":"p1","story":{"text":"步兵守住了仓库"}}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        var order = new List<string>();
        hooks.Register(RuleTiming.RoundStart, RuleHookScope.P1, 0, "test.open", (context, _) =>
            Assert.Contains(context.Board.Story!.Events, entry => entry.Id == "opening" && entry.Seq == 0));
        hooks.Register(RuleTiming.RoundStatus, RuleHookScope.P2, 0, "test.p2", (_, _) => order.Add("p2"));
        hooks.Register(RuleTiming.RoundStatus, RuleHookScope.P1, 0, "test.p1", (context, _) =>
        {
            Assert.Contains(context.Board.Story!.Events, entry => entry.Id == "status");
            order.Add("p1");
        });
        foreach (var scope in new[] { RuleHookScope.Mission, RuleHookScope.P1, RuleHookScope.P2 })
            hooks.Register(RuleTiming.RoundEnd, scope, 0, $"test.ordinary:{scope}", (_, _) => order.Add("普通"));
        hooks.Register(RuleTiming.MissionEnd, RuleHookScope.P1, 0, "test.cleanup", (context, _) =>
        {
            order.Add("清理");
            var index = context.Board.Trackers.FindIndex(tracker => tracker.Id == "threat");
            context.Board.Trackers[index] = context.Board.Trackers[index] with { Value = 3 };
        });

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "步兵", token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal(new[] { "p1", "p2" }, order);

        var finished = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(new[] { "p1", "p2", "清理" }, order);
        Assert.Equal(1, finished.Round);
        var result = finished.Story!.Result!;
        Assert.Equal("priority", result.Id);
        Assert.Equal(30, Assert.Single(result.RewardPreview!.Sides.P2.Values).Value);
        Assert.Equal(3, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Contains(finished.Log, entry => entry.Seq == finished.Seq && entry.Text.Contains("任务结束"));
        Assert.Contains(finished.Story.Events, entry => entry.Seq == finished.Seq && entry.Id == "end");

        var restored = await officer.Apply(new { type = "undo" }, token);
        Assert.Null(restored.Story!.Result);
        Assert.DoesNotContain(restored.Story.Events, entry => entry.Id == "end");
        Assert.All(restored.Log.Where(entry => entry.Seq == finished.Seq), entry => Assert.True(entry.Undone));
    }

    [Fact]
    public async Task MissionEventEffectCanCheckThisRoundWithoutLosingTaskHistory()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"beacon","name":"点亮信标","mode":"manual","repeat":"perRound",
                "when":{"type":"manual"},"hint":{"text":"点亮信标"}},
              {"id":"record","name":"登记信号","repeat":"perRound",
                "when":{"type":"round","timing":"statusStart"}}
            ]
            """);
        script["setup"]!["trackers"] = JsonNode.Parse("""
            [{"id":"signal-count","name":"信号记录","value":0}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"record-beacon","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"record"},
              "operations":[
                {"type":"if","condition":{"type":"missionEvent","ref":"beacon"},
                  "then":[{"type":"resource","target":"p1","resourceId":"signal-count","delta":1}]},
                {"type":"if","condition":{"type":"missionEvent","ref":"beacon","scope":"round"},
                  "then":[{"type":"resource","target":"p1","resourceId":"signal-count","delta":2}]}
              ]}]
            """);
        package["effects"]![0]!["source"]!["ref"] = package["scenarios"]![0]!["id"]!.GetValue<string>();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);

        async Task<int> CountSignals()
        {
            var status = await hero.Apply(new { type = "round.end" }, token);
            await guard.Apply(new { type = "round.statusDone" }, token);
            return status.Trackers.Single(tracker => tracker.Id == "signal-count").Value;
        }

        Assert.Equal(0, await CountSignals());
        await guard.Apply(new { type = "story.trigger", eventId = "beacon" }, token);
        Assert.Equal(3, await CountSignals());
        Assert.Equal(4, await CountSignals());
        await guard.Apply(new { type = "story.trigger", eventId = "beacon" }, token);
        Assert.Equal(7, await CountSignals());
    }

    [Fact]
    public async Task StatusStartWaitsForMissionEventChoiceBeforeIncreasingThreatAndReadying()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"signal","name":"检查信号","audience":"p2","repeat":"perRound",
              "when":{"type":"round","timing":"statusStart"}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"signal-choice","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"signal"},
              "operations":[{"type":"choose","choiceId":"signal-cell","required":true,"prompt":"选择信号格",
                "source":{"kind":"playerChoice","objectKind":"space"}}],"logZh":"已检查信号。"},
             {"id":"relay-choice","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["round.beforeStatus"],
              "operations":[{"type":"choose","choiceId":"relay-cell","required":true,"prompt":"选择中继格",
                "source":{"kind":"playerChoice","objectKind":"space"}}],"logZh":"已设置中继。"}]
            """);
        foreach (var effect in package["effects"]!.AsArray())
            effect!["source"]!["ref"] = package["scenarios"]![0]!["id"]!.GetValue<string>();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var group = (await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token)).Groups[^1];
        var before = await guard.Apply(new { type = "group.setActivated", groupId = group.Id, activated = true }, token);

        var paused = await hero.Apply(new { type = "round.end" }, token);
        var choice = Assert.IsType<ChoiceView>(paused.Action.Choice);
        Assert.Equal("选择信号格", choice.Prompt);
        Assert.False(JsonSerializer.SerializeToElement(before, Database.Json).TryGetProperty("statusStarting", out _));
        Assert.True(JsonSerializer.SerializeToElement(paused, Database.Json).GetProperty("statusStarting").GetBoolean());
        var waiting = await guard.View(view => view.Seq == paused.Seq, token);
        Assert.Equal("p2", waiting.Action.WaitingFor);
        // 任务是公开的，等待方也看得到来源，看不到提示和选项。
        Assert.Equal("mission", choice.Source!.Kind);
        Assert.Equal(new ChoiceView(choice.OptionCount) { Source = choice.Source }, waiting.Action.Choice);
        Assert.Equal("activation", paused.Phase);
        Assert.Equal(before.Trackers, paused.Trackers);
        Assert.True(waiting.StatusStarting);
        // 未部署的组只有指挥官方能看到。两席都要核对暂停、恢复和撤销。
        Assert.DoesNotContain(paused.Groups, item => item.Id == group.Id);
        Assert.True(waiting.Groups.Single(item => item.Id == group.Id).Activated);
        Assert.Equal("choicePending", (await guard.Do(new { type = "round.statusDone" }, token)).Code);

        var followUp = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = choice.Options![0].Id, seq = paused.Seq, requestId = "choose-signal-cell" }, token);
        var relay = Assert.IsType<ChoiceView>(followUp.Action.Choice);
        Assert.Equal("选择中继格", relay.Prompt);
        Assert.True(followUp.StatusStarting);
        Assert.Equal("activation", followUp.Phase);
        Assert.Equal(before.Trackers, followUp.Trackers);
        var result = await hero.Apply(new { type = "choice.resolve", choiceId = relay.Id,
            optionId = relay.Options![0].Id, seq = followUp.Seq, requestId = "choose-relay-cell" }, token);
        Assert.Equal(paused.Seq, result.Seq);
        Assert.Equal("status", result.Phase);
        Assert.Null(result.Action.Choice);
        Assert.False(JsonSerializer.SerializeToElement(result, Database.Json).TryGetProperty("statusStarting", out _));
        var level = before.Trackers.Single(tracker => tracker.Id == "threat-level").Value;
        Assert.Equal(before.Trackers.Single(tracker => tracker.Id == "threat").Value + level,
            result.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.DoesNotContain(result.Groups, item => item.Id == group.Id);
        var ready = await guard.View(view => view.Seq == result.Seq && view.Phase == "status", token);
        Assert.False(ready.Groups.Single(item => item.Id == group.Id).Activated);
        var log = result.Log.Where(entry => entry.Seq == result.Seq).Select(entry => entry.Text).ToList();
        Assert.Single(log, entry => entry.Contains("按威胁等级增加"));
        var effectIndex = log.FindIndex(entry => entry.Contains("已检查信号"));
        Assert.InRange(effectIndex, 0, log.FindIndex(entry => entry.Contains("按威胁等级增加")) - 1);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal("activation", undone.Phase);
        Assert.Equal(before.Trackers, undone.Trackers);
        Assert.False(undone.StatusStarting);
        Assert.DoesNotContain(undone.Groups, item => item.Id == group.Id);
        var restored = await guard.View(view => view.Seq == undone.Seq, token);
        Assert.True(restored.Groups.Single(item => item.Id == group.Id).Activated);
    }

    [Fact]
    public async Task RoundEndStoryEffectsKeepPriorityAfterChoicesAndDefeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        ((JsonArray)package["units"]!).Single(unit => (string?)unit!["id"] == "p1-unit-1")!["figures"] = 1;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"order","name":"选择清点顺序","when":{"type":"round","timing":"end","rounds":[1]},
                "choice":{"seat":"p2","options":["inspect"]}},
              {"id":"inspect","name":"检查信标","mode":"manual","when":{"type":"manual"},
                "hint":{"text":"检查信标"}},
              {"id":"inventory","name":"登记补给","when":{"type":"round","timing":"end","rounds":[1]}},
              {"id":"received","name":"收到信号","when":{"type":"storySignal","id":"inspection-resolved"}}
            ]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"inspect","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"inspect"},
              "operations":[
                {"type":"choose","choiceId":"observer","required":true,"prompt":"选择观察员",
                  "source":{"kind":"playerChoice","objectKind":"figure","relation":"ally"}},
                {"type":"damage","amount":20,"resolveDamageHooks":true,
                  "target":{"kind":"region","selector":"depot","objectKind":"figure","seat":"p1"}},
                {"type":"emitStorySignal","id":"inspection-resolved","figure":"choice.observer"}
              ]}]
            """);
        package["effects"]![0]!["source"]!["ref"] = scenario["id"]!.GetValue<string>();
        // 公开剧情选项由本次剧情待选的座位结算。
        script["events"]![1]!["audience"] = "p2";
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var order = new List<string>();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.MissionEvent, RuleHookScope.Mission, -1, "test.story-effect", (_, trigger) =>
            order.Add(EffectRuntime.Field(trigger.Data, "values").GetProperty("mission.eventId").GetString()!));
        hooks.Register(RuleTiming.RoundEnd, RuleHookScope.P1, 0, "test.officer", (_, _) => order.Add("p1"));
        hooks.Register(RuleTiming.RoundEnd, RuleHookScope.P2, 0, "test.hero", (_, _) => order.Add("p2"));
        hooks.Register(RuleTiming.FigureDefeated, RuleHookScope.P1, 0, "test.defeat", (rules, _) =>
        {
            order.Add("defeat");
            rules.Enqueue(RuleTiming.MissionOpenDeployment, "follow-up", parentTiming: RuleTiming.FigureDefeated);
        });
        hooks.Register(RuleTiming.MissionOpenDeployment, RuleHookScope.Mission, 0, "test.deploy", (_, trigger) =>
        {
            if (trigger.Key == "follow-up")
                order.Add("deploy");
        });

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);
        var paused = await guard.Apply(new { type = "round.statusDone" }, token);
        var choice = Assert.IsType<ChoiceView>((await hero.View(view => view.Seq == paused.Seq, token)).Action.Choice);
        Assert.Equal("选择清点顺序", choice.Prompt);
        Assert.Empty(order);

        var observing = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = "inspect", seq = paused.Seq, requestId = "choose-inspection" }, token);
        choice = Assert.IsType<ChoiceView>(observing.Action.Choice);
        Assert.Equal("选择观察员", choice.Prompt);
        Assert.Equal(["order", "inspect"], order);
        var finished = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = choice.Options![0].Id, seq = observing.Seq, requestId = "choose-observer" }, token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(2, finished.Round);
        Assert.Equal(["order", "inspect", "defeat", "inventory", "received", "p1", "p2"], order.Where(id => id != "deploy"));
        Assert.InRange(order.IndexOf("deploy"), order.IndexOf("defeat") + 1, order.IndexOf("p1") - 1);
    }

    [Fact]
    public async Task RewardChoicesSurviveRestartAndSettlementDoesNotPayTwice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        ChoiceView rewardChoice;
        string campaignId, roomId, officerId, heroId;
        long seq;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            await using var officer = new TableSession(app);
            await using var hero = new TableSession(app);
            officerId = officer.PlayerId;
            heroId = hero.PlayerId;
            http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
            var package = await CampaignPreparationTests.PreparationPackage(http);
            var result = package["scenarios"]![0]!["script"]!["results"]![0]!;
            result["mode"] = "auto";
            result["when"] = JsonNode.Parse("""{"type":"timing","timing":"round.status"}""");
            result["rewards"]![0]!["nameZh"] = "任务奖励";
            result["rewards"]![1]!["mayDefer"] = true;
            result["rewards"]!.AsArray().Add(JsonNode.Parse("""
                {"seat":"p1","kind":"value","resource":"xp","name":"经验值","amount":1}
                """));
            result["rewards"]!.AsArray().Add(JsonNode.Parse("""
                {"seat":"p2","kind":"value","resource":"xp","name":"补给经验","amount":2,"chooseHero":true}
                """));
            var nextScenario = package["scenarios"]![0]!.DeepClone();
            nextScenario["id"] = "supplies-next";
            nextScenario["script"]!["results"]![0]!.AsObject().Remove("rewards");
            package["scenarios"]!.AsArray().Add(nextScenario);
            package["storybooks"]![0]!["missions"]![1]!["scenarioId"] = "supplies-next";
            using var imported = await StoryDataTests.Import(http, package);
            imported.EnsureSuccessStatusCode();

            var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
            var campaign = await Post(http, "/api/campaigns", new
            {
                name = "补给任务", packageId = "story-test", storybookId = "depot", seat = "p1",
                heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side }
            }, token);
            campaignId = (string)campaign["id"]!;
            await Post(http, $"/api/campaigns/{campaignId}/preparation/setup",
                new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
            roomId = (string)(await Post(http, "/api/rooms", new
            {
                name = "仓库", mode = "campaign", campaignId, missionId = "first", version = 1
            }, token))["roomId"]!;
            await officer.Connect(roomId, "守卫", token);
            await hero.Join(roomId, "步兵", "p2", token);
            var ended = await hero.Apply(new { type = "round.end" }, token);
            seq = ended.Seq;
            rewardChoice = Assert.IsType<ChoiceView>(ended.Action.Choice);
            Assert.Equal("campaign.reward", rewardChoice.Kind);
            Assert.Contains(rewardChoice.Options!, option => option.Id == "defer");
            var other = await officer.View(view => view.Seq == seq, token);
            Assert.NotNull(rewardChoice.GrantId);
            Assert.Contains(ended.Story!.Result!.RewardPreview!.CardGrants!, grant => grant.Id == rewardChoice.GrantId);
            Assert.Null(other.Action.Choice?.GrantId);
            foreach (var rewards in new[] { ended.Story!.Result!.RewardPreview!, other.Story!.Result!.RewardPreview! })
            {
                Assert.Contains(rewards.ResourceGrants!, g => g.Amount == 2 && g.Label == "任务奖励");
                Assert.Contains(rewards.ResourceGrants!, g => g.Amount == 2 && g.Label == "补给经验");
                Assert.Contains(rewards.ResourceGrants!, g => g.Amount == 1 && g.Label is null);
                Assert.Contains(rewards.Calculations!, c => c.Text.StartsWith("任务奖励", StringComparison.Ordinal));
                Assert.Contains(rewards.Calculations!, c => c.Text.StartsWith("补给经验", StringComparison.Ordinal));
            }
            Assert.Null(other.Action.Choice!.Options);
            Assert.Null(other.Action.Choice.Id);
            Assert.DoesNotContain(other.Story!.Result!.RewardPreview!.Notes, note => note == "延后领取任务奖励");
            Assert.False((await hero.Do(new { type = "campaign.settle", sides = ended.Story!.Result!.RewardPreview!.Sides }, token)).Ok);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var player = new TableSession(restarted, heroId);
        var rejoined = await player.Connect(roomId, "步兵", token);
        Assert.Equal(seq, rejoined.Seq);
        Assert.Equal(rewardChoice.Id, rejoined.Action.Choice!.Id);
        Assert.Equal(rewardChoice.GrantId, rejoined.Action.Choice.GrantId);
        Assert.Equal(rewardChoice.Options, rejoined.Action.Choice.Options);
        var deferred = await player.Apply(new
        {
            type = "choice.resolve", seq, choiceId = rewardChoice.Id, requestId = "defer-card", optionId = "defer"
        }, token);
        var selected = await player.Apply(new
        {
            type = "choice.resolve", seq, choiceId = deferred.Action.Choice!.Id, requestId = "select-xp", optionId = "hero:scout"
        }, token);
        Assert.Equal(seq, selected.Seq);
        Assert.Null(selected.Action.Choice);
        var preview = selected.Story!.Result!.RewardPreview!;
        var deferredCard = Assert.Single(preview.CardGrants!);
        Assert.True(deferredCard.Deferred);
        Assert.Equal(2, preview.ResourceGrants!.Count(grant => grant.Resource == "xp" && grant.HeroId == "scout"));

        var settle = new { type = "campaign.settle", requestId = "settle", campaignVersion = selected.CampaignVersion, sides = preview.Sides };
        var settled = await player.Apply(settle, token);
        Assert.Equal(settled.Seq, (await player.Do(settle, token)).Seq);
        using var httpAfter = restarted.CreateClient();
        httpAfter.DefaultRequestHeaders.Add("X-Player-Id", heroId);
        var campaignAfter = (await httpAfter.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}", token))!;
        Assert.Single(campaignAfter["tasks"]!.AsArray());
        Assert.Equal(2, campaignAfter["ownedCards"]!.AsArray().Count(card => (string?)card!["cardDefId"] == "reward"));
        Assert.Equal(6, (double)campaignAfter["sides"]!["p2"]!["values"]!.AsArray()
            .Single(row => (string?)row!["resource"] == "xp" && (string?)row["heroId"] == "scout")!["value"]!);

        using var officerHttp = restarted.CreateClient();
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officerId);
        var finishPath = $"/api/campaigns/{campaignId}/preparation/finish";
        var upgraded = await Post(httpAfter, finishPath + "-class", new { version = (int)campaignAfter["version"]! }, token);
        var heroFinished = await Post(httpAfter, finishPath, new { version = (int)upgraded["version"]! }, token);
        var prepared = await Post(officerHttp, finishPath, new { version = (int)heroFinished["version"]! }, token);
        var nextRoom = await Post(officerHttp, "/api/rooms", new
        {
            name = "下一个补给点", mode = "campaign", campaignId, missionId = "next", version = (int)prepared["version"]!
        }, token);
        await using var nextPlayer = new TableSession(restarted, heroId);
        await nextPlayer.Connect((string)nextRoom["roomId"]!, "步兵", token);
        var nextEnded = await nextPlayer.Apply(new { type = "round.end" }, token);
        Assert.Equal(deferredCard.Id, Assert.Single(nextEnded.Story!.Result!.RewardPreview!.CardGrants!).Id);
        var nextChoice = Assert.IsType<ChoiceView>(nextEnded.Action.Choice);
        Assert.DoesNotContain(nextChoice.Options!, option => option.Id == "defer");
        var nextSelected = await nextPlayer.Apply(new
        {
            type = "choice.resolve", seq = nextEnded.Seq, choiceId = nextChoice.Id, requestId = "receive-card", optionId = "hero:scout"
        }, token);
        await nextPlayer.Apply(new
        {
            type = "campaign.settle", sides = nextSelected.Story!.Result!.RewardPreview!.Sides
        }, token);
        var finalCampaign = (await httpAfter.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}", token))!;
        Assert.Equal(2, finalCampaign["tasks"]!.AsArray().Count);
        Assert.Equal(3, finalCampaign["ownedCards"]!.AsArray().Count(card => (string?)card!["cardDefId"] == "reward"));
    }

    [Fact]
    public void LegacySnapshotsDefaultToNoContinuationOrDeferredRewards()
    {
        var state = JsonSerializer.Deserialize<StoryState>(
            """{"storybookId":"depot","missionId":"crate-run","missionNo":1}""", Database.Json)!;
        Assert.False(state.AdvanceAfterRoundEnd);
        Assert.False(state.UsesRewardChoices);
        var campaign = JsonSerializer.Deserialize<CampaignStory>(
            """{"storybookId":"depot","players":{},"heroes":[],"stepId":"opening"}""", Database.Json)!;
        Assert.Empty(campaign.DeferredCards);
        Assert.Empty(campaign.DeferredResources);
    }

    private static async Task<JsonObject> Post(HttpClient http, string path, object payload, CancellationToken token)
    {
        using var response = await http.PostAsJsonAsync(path, payload, token);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
        return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
    }
}

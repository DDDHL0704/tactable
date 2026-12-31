using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class RuleChoiceTests
{
    [Fact]
    public async Task RejectedChoiceFromAnotherTabKeepsLobbyOrder()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token, "campaign");
        await using var officer = new TableSession(app);
        await using var otherTab = new TableSession(app, officer.PlayerId);
        await using var hero = new TableSession(app);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Join(room, "运输队", "p2", token);
        await otherTab.Connect(room, "守卫", token);
        await officer.Apply(new { type = "round.end" }, token);
        var paused = await officer.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
        var older = await otherTab.View(view => view.Seq == paused.Seq && view.Action.Choice != null, token);
        var late = Resolve(older.Action.Choice!.Id!, older.Seq, "finish", "late-review");
        await officer.Apply(Resolve(paused.Action.Choice!.Id!, paused.Seq, "finish", "round-review").Operation(), token);

        var newer = await TableSession.Create(http, token, "campaign");
        async Task<RoomSummary[]> Lobby() => (await http.GetFromJsonAsync<RoomSummary[]>("/api/rooms", token))!;
        var before = await Lobby();
        Assert.Equal(newer, before.First().RoomId);
        var refused = await otherTab.Do(late.Operation(), token);
        Assert.Equal("choiceExpired", refused.Code);
        var after = await Lobby();
        Assert.Equal(before.Single(item => item.RoomId == room).UpdatedAt, after.Single(item => item.RoomId == room).UpdatedAt);
        Assert.Equal(newer, after.First().RoomId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoverChoiceByRequestAfterReconnectAndKeepSameSequenceViewsOrdered(bool completed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await TableSession.Create(http, token, "campaign");
        await using var hero = new TableSession(app);
        await hero.Join(room, "运输队", "p2", token);
        var player = Guid.NewGuid().ToString();
        ChoiceRequest request;
        await using (var original = new TableSession(app, player))
        {
            await original.Join(room, "守卫", "p1", token);
            await original.Apply(new { type = "round.end" }, token);
            var paused = await original.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
            request = Resolve(paused.Action.Choice!.Id!, paused.Seq, "finish", "round-review");
            if (completed)
            {
                await original.Apply(request.Operation(), token);
                await hero.Apply(new { type = "round.end" }, token);
            }
        }

        await using var commander = new TableSession(app, player);
        var joined = await commander.Connect(room, "守卫", token);
        Assert.Equal(request.Seq + (completed ? 1 : 0), joined.Seq);
        Assert.Equal(new TableResult(true, Seq: request.Seq), await commander.Do(request.Operation(), token));
        var current = completed ? joined : await commander.View(v => v.Action.Choice is null, token);
        if (!completed)
            Assert.True(current.ViewOrder > joined.ViewOrder);
        await hero.Invoke<object?>("Chat", ["交接"], token);
        var message = await commander.View(v => v.Chat.Any(m => m.Text == "交接"), token);
        Assert.True(message.ViewOrder > current.ViewOrder);
        Assert.True((await hero.Invoke<TableResult>("LeaveSeat", [], token)).Ok);
        var vacant = await commander.View(v => v.Seats["p2"].PlayerId is null, token);
        Assert.True(vacant.ViewOrder > message.ViewOrder);
        Assert.Equal(joined.Seq, vacant.Seq);
        Assert.Equal(2, vacant.Round);
        Assert.Null(vacant.Action.Choice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StatusChoiceChecksSeatAndVersionAndUndoRevertsEntireBatch(bool resolveBeforeUndo)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token, "campaign");
        await using var commander = new TableSession(app);
        await using var hero = new TableSession(app);
        await commander.Join(roomId, "守卫", "p1", token);
        await hero.Join(roomId, "运输队", "p2", token);
        var status = await commander.Apply(new { type = "round.end" }, token);
        var paused = await commander.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
        var choice = Assert.IsType<ChoiceView>(paused.Action.Choice);
        Assert.NotNull(choice.Id);
        Assert.Equal("status.confirmFinish", choice.Kind);
        Assert.Equal("要不要结束本轮部署和增援？", choice.Prompt);
        Assert.Equal(new[] { "finish", "continue" }, choice.Options!.Select(option => option.Id));
        Assert.Equal(status.Round, paused.Round);
        Assert.Empty(paused.Action.Available);
        Assert.Null(paused.Action.WaitingFor);

        var waiting = await hero.View(view => view.Seq == paused.Seq, token);
        Assert.Equal("p1", waiting.Action.WaitingFor);
        Assert.Equal(new ChoiceView(2), waiting.Action.Choice);
        Assert.Empty(waiting.Action.Available);
        Assert.Equal("choicePending", (await commander.Do(new { type = "round.statusDone" }, token)).Code);

        var request = Resolve(choice.Id, paused.Seq, "finish", "finish-status");
        await ExpectError(hero, request, "choiceSeat", "这个待选由另一方选择", token);
        await ExpectError(commander, request with { Seq = status.Seq, RequestId = "old-version" },
            "staleChoice", "待选版本已过期，请刷新桌面", token);
        await ExpectError(commander, request with { OptionId = "missing", RequestId = "bad-option" },
            "choiceOption", "这个待选没有该选项", token);

        var batchId = paused.Log[^1].BatchId;
        if (resolveBeforeUndo)
        {
            var finished = await commander.Apply(request.Operation(), token);
            Assert.Equal(paused.Seq, finished.Seq);
            Assert.Equal(status.Round + 1, finished.Round);
            Assert.Null(finished.Action.Choice);
            var expected = new TableResult(true, Seq: paused.Seq);
            Assert.Equal(expected, await commander.Do(request.Operation(), token));
            Assert.All(finished.Log.Where(entry => entry.Seq == paused.Seq), entry => Assert.Equal(batchId, entry.BatchId));
        }

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(paused.Seq + 1, undone.Seq);
        Assert.Equal(status.Round, undone.Round);
        Assert.Equal(status.Phase, undone.Phase);
        Assert.Equal(status.Trackers, undone.Trackers);
        Assert.Null(undone.Action.Choice);
        Assert.All(undone.Log.Where(entry => entry.BatchId == batchId), entry => Assert.True(entry.Undone));
        await ExpectError(commander, request with { RequestId = "after-undo" },
            "choiceExpired", "这个待选已过期，请刷新桌面", token);
    }

    [Fact]
    public async Task HookChoiceResumesSameQueueAfterReconnectAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        TableView paused;
        await using (var original = new TactableApp(storage.DataPath))
        {
            RegisterHooks(original);
            using var http = original.CreateClient();
            roomId = await TableSession.Create(http, token, "campaign");
            await using var player = new TableSession(original, playerId);
            await player.Join(roomId, "守卫", "p1", token);
            paused = await player.Apply(new { type = "round.end" }, token);
            Assert.Equal(new[] { "任务" }, HookLog(paused));
            Assert.Contains(paused.Log, entry => entry.Text == "内部调度");
            await using var spectator = new TableSession(original);
            var publicView = await spectator.Connect(roomId, "旁观者", token);
            Assert.Equal(new ChoiceView(1), publicView.Action.Choice);
            Assert.DoesNotContain(publicView.Log, entry => entry.Text == "内部调度");
            await using var reconnected = new TableSession(original, playerId);
            AssertSameChoice(paused, await reconnected.Connect(roomId, "守卫", token));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        RegisterHooks(restarted);
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(roomId, "守卫", token);
        AssertSameChoice(paused, resumed);
        Assert.Equal(new[] { "任务" }, HookLog(resumed));
        var finished = await restored.Apply(Resolve(resumed.Action.Choice!.Id!, resumed.Seq, "keep", "resume-hooks").Operation(), token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(paused.Seq, finished.Seq);
        Assert.Equal(new[] { "任务", "继续调度", "p1 第一项", "p1 第二项", "p1 下一项", "p2", "队尾" }, HookLog(finished));

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal("activation", undone.Phase);
        Assert.Null(undone.Action.Choice);
        Assert.All(undone.Log.Where(entry => entry.Seq == paused.Seq), entry => Assert.True(entry.Undone));
    }

    [Fact]
    public async Task RoundChoicesRestartHookLimitsButKeepDeduplicationAcrossRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        var executed = 0;

        void Register(TactableApp app)
        {
            var hooks = app.Services.GetRequiredService<RuleHooks>();
            for (var i = 0; i < 3; ++i)
                hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, i, $"check-{i}", (_, _) => ++executed);
            hooks.Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0, "start", (rules, _) =>
                Stage(rules, "deploy", "attack"));
            hooks.RegisterChoice("attack", (rules, _, _) => Stage(rules, "attack", "inspect"));
            hooks.RegisterChoice("inspect", (rules, _, _) => Stage(rules, "inspect", null));
        }

        static void Stage(RuleBatchContext rules, string stage, string? next)
        {
            // 每段 120 次，跨段重复登记首个触发，仍只应执行一次。
            rules.Enqueue(RuleTiming.AfterAction, "deploy-0");
            for (var i = 0; i < 40; ++i)
                rules.Enqueue(RuleTiming.AfterAction, $"{stage}-{i}");
            if (next is not null)
                rules.Ask("p1", next, "选择下一步", [new("go", "继续")], next);
        }

        await using (var app = new TactableApp(storage.DataPath))
        {
            Register(app);
            using var http = app.CreateClient();
            roomId = await TableSession.Create(http, token, "campaign");
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "守卫", "p1", token);
            var paused = await player.Apply(new { type = "round.end" }, token);
            var attack = Assert.IsType<ChoiceView>(paused.Action.Choice);
            Assert.Equal("attack", attack.Kind);
            var next = await player.Apply(Resolve(attack.Id!, paused.Seq, "go", "attack-step").Operation(), token);
            Assert.Equal("inspect", next.Action.Choice?.Kind);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        Register(restarted);
        await using var restored = new TableSession(restarted, playerId);
        var resumed = await restored.Connect(roomId, "守卫", token);
        var inspect = Assert.IsType<ChoiceView>(resumed.Action.Choice);
        var status = await restored.Apply(Resolve(inspect.Id!, resumed.Seq, "go", "check-step").Operation(), token);
        Assert.Null(status.Action.Choice);
        Assert.Equal(360, executed);
        var finished = await restored.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(resumed.Round + 1, finished.Round);
    }

    [Fact]
    public async Task ExcessiveHooksDiscardTheCurrentOperation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0, "repeat", (rules, trigger) =>
        {
            rules.Log("test.repeat", "循环触发");
            rules.Enqueue(trigger.Timing, trigger.Key + "-next");
        });
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token, "campaign");
        await using var player = new TableSession(app);
        var before = await player.Join(roomId, "守卫", "p1", token);
        var rejected = await player.Do(new { type = "round.end" }, token);
        Assert.False(rejected.Ok);
        Assert.Equal("规则效果触发次数超过上限", rejected.Error);
        await using var reconnected = new TableSession(app, player.PlayerId);
        var after = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal(before.Seq, after.Seq);
        Assert.Equal(before.Phase, after.Phase);
        Assert.Equal(before.Log, after.Log);
        Assert.Null(after.Action.Choice);
    }

    private static void RegisterHooks(TactableApp app)
    {
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        const string timing = RuleTiming.RoundStatus;
        hooks.Register(timing, RuleHookScope.P2, 0, "other", (rules, _) => Trace(rules, "p2"));
        hooks.Register(timing, RuleHookScope.P1, 1, "b", (rules, _) => Trace(rules, "p1 第二项"));
        hooks.Register(timing, RuleHookScope.P1, 2, "a-later", (rules, _) => Trace(rules, "p1 下一项"));
        hooks.Register(timing, RuleHookScope.P1, 1, "a", (rules, _) => Trace(rules, "p1 第一项"));
        hooks.Register(timing, RuleHookScope.Mission, 9, "mission", (rules, trigger) =>
        {
            Trace(rules, "任务");
            rules.Log("test.trace", "内部调度", "p1");
            rules.Enqueue(RuleTiming.AfterAction, trigger.Key);
            rules.Ask("p1", "dispatch", "请选择调度方式", [new("keep", "沿用计划")],
                "dispatch", JsonSerializer.SerializeToElement(trigger.Key));
        });
        hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, 0, "child", (rules, _) => Trace(rules, "队尾"));
        hooks.RegisterChoice("dispatch", (rules, option, data) =>
        {
            Assert.Equal("keep", option);
            Trace(rules, "继续调度");
            rules.Enqueue(timing, data!.Value.GetString()!);
            rules.Enqueue(RuleTiming.AfterAction, data.Value.GetString()!);
        });
    }

    private static void Trace(RuleBatchContext rules, string text) => rules.Log("test.trace", "顺序 " + text);

    private static string[] HookLog(TableView view) => view.Log.Where(entry => entry.Text.StartsWith("顺序 "))
        .Select(entry => entry.Text["顺序 ".Length..]).ToArray();

    private static void AssertSameChoice(TableView before, TableView after)
    {
        Assert.Equal(before.Seq, after.Seq);
        Assert.NotNull(before.Action.Choice);
        Assert.Equal(JsonSerializer.Serialize(before.Action.Choice), JsonSerializer.Serialize(after.Action.Choice));
    }

    private static async Task ExpectError(TableSession player, ChoiceRequest request, string code, string message,
        CancellationToken token)
    {
        var result = await player.Do(request.Operation(), token);
        Assert.False(result.Ok);
        Assert.Equal(code, result.Code);
        Assert.Equal(message, result.Error);
    }

    private static ChoiceRequest Resolve(string choiceId, long seq, string optionId, string requestId) =>
        new(choiceId, optionId, requestId, seq);

    private sealed record ChoiceRequest(string ChoiceId, string OptionId, string RequestId, long Seq)
    {
        public object Operation() => new { type = "choice.resolve", choiceId = ChoiceId, optionId = OptionId,
            requestId = RequestId, seq = Seq };
    }
}

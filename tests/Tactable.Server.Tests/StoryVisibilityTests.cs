using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Stories;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR.Client;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryVisibilityTests
{
    [Theory]
    [InlineData(false, false, 1, "objective", "达成目标：完成清点")]
    [InlineData(false, false, 2, "objective", null)]
    [InlineData(false, false, 0, "objective", null)]
    [InlineData(true, false, 1, null, null)]
    [InlineData(false, true, 1, null, null)]
    public async Task OnlyPublicGoalsExplainTheEnding(bool privateCounter, bool privateEvent, int publicGoals,
        string? expected, string? text)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"score","name":"进度","value":1}]""");
        if (privateCounter)
            script["setup"]!["trackers"]![0]!["owner"] = "p1";
        if (privateEvent)
            script["events"]![0]!["audience"] = "p1";
        script["objectives"] = JsonNode.Parse("""
            [{"id":"hold","seat":"p1","audience":"all","text":"守住仓库"},
             {"id":"watch","seat":"p1","text":"等待回信"}]
            """);
        if (publicGoals == 2)
            script["objectives"]![1]!["audience"] = "all";
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"objective.set","objective":{"id":"hold","seat":"p1","audience":"all","text":"核对","textZh":"完成清点"}},
             {"type":"tracker.adjust","id":"score","delta":1}]
            """);
        if (publicGoals == 0)
            script["events"]![0]!["actions"]![0]!["objective"]!["audience"] = "p1";
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p1","story":{"text":"守住了"},
              "when":{"type":"all","conditions":[{"type":"event","eventId":"check"},
                {"type":"tracker","id":"score","op":"gte","value":2}]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var ended = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        foreach (var view in new[] { ended, await hero.View(view => view.Seq == ended.Seq, token) })
        {
            Assert.Equal(expected, view.Story!.Result!.Reason);
            Assert.Equal(text, view.Story.Result.ReasonText);
        }
    }

    [Fact]
    public async Task BothSeatsSeeEachObjectiveTrackerThresholdOnceInFirstSeenOrder()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse("""
            [{"id":"north","name":"据点","value":1},{"id":"south","name":"据点","value":1}]
            """);
        script["objectives"] = JsonNode.Parse("""
            [{"id":"goal","seat":"p1","audience":"all","text":"占领据点","progressKinds":["tracker"]}]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"early","winner":"p1","story":{"text":"提前占领"},"when":{"type":"all","conditions":[
              {"type":"round","timing":"end","rounds":[2]},
              {"type":"tracker","id":"north","op":"gte","value":4}]}},
             {"id":"late","winner":"p1","story":{"text":"占领完成"},"when":{"type":"any","conditions":[
              {"type":"tracker","id":"north","op":"gte","value":6},
              {"type":"tracker","id":"north","op":"gte","value":4},
              {"type":"tracker","id":"south","op":"gte","value":4}]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var first = await hero.Connect(room, "运输队", token);
        var second = await officer.Join(room, "守卫", "p1", token);
        Assert.Equal(new[] { 4, 6, 4 }, first.Story!.Progress!.Select(p => p.Total));
        Assert.Equal(new[] { "north", "north", "south" }, first.Story.Progress!.Select(p => p.TrackerId));
        Assert.All(first.Story.Progress!, p => Assert.Null(p.TokenIds));
        Assert.Equal(first.Story.Progress, second.Story!.Progress);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("covered")]
    [InlineData("private")]
    [InlineData("ambiguous")]
    [InlineData("separate")]
    public async Task OnlyRecognizableGoalTokensAreLinkedUntilRemoved(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var markers = scenario["tokens"]!;
        markers[0]!["faceUp"] = mode != "covered";
        if (mode == "private")
            markers[0]!["audience"] = "p1";
        markers[1]!["ref"] = "second";
        markers[1]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["objectives"] = JsonNode.Parse("""
            [{"id":"other","seat":"p2","audience":"all","text":"清点"},
             {"id":"goal","seat":"p2","audience":"all","text":"清点","progressKinds":["removed"]}]
            """);
        if (mode == "ambiguous")
            script["objectives"]![0]!["progressKinds"] = new JsonArray("removed");
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"完成"},
              "when":{"type":"token","refs":["crate","second"],"state":"removed","reason":"claimed","minCount":2}}]
            """);
        if (mode == "separate")
            script["results"]![0]!["when"] = JsonNode.Parse("""
                {"type":"all","conditions":[
                  {"type":"token","refs":["second"],"state":"removed"},
                  {"type":"token","refs":["crate"],"state":"removed"}]}
                """);
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"token.remove","ref":"crate","reason":"claimed"}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        await using var spectator = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var heroes = await hero.Connect(room, "运输队", token);
        var host = await officer.Join(room, "守卫", "p1", token);
        var watching = await spectator.Connect(room, "看客", token);
        if (mode == "separate")
        {
            // 同一目标下两项计数，条件顺序与桌面相反。
            foreach (var view in new[] { heroes, host, watching })
                Assert.Collection(view.Story!.Progress!,
                    item => Assert.Equal(view.Tokens[1].Id, Assert.Single(item.TokenIds!)),
                    item => Assert.Equal(view.Tokens[0].Id, Assert.Single(item.TokenIds!)));
            return;
        }
        if (mode == "ambiguous")
        {
            Assert.All(new[] { heroes, host, watching }, view => Assert.Null(view.Story!.Progress));
            return;
        }
        Assert.Equal(host.Tokens.Select(t => t.Id), Assert.Single(host.Story!.Progress!).TokenIds);
        foreach (var view in new[] { heroes, watching })
        {
            if (mode == "private")
            {
                Assert.Null(view.Story!.Progress);
                continue;
            }
            var item = Assert.Single(view.Story!.Progress!);
            Assert.Equal("goal", item.ObjectiveId);
            Assert.Null(item.TrackerId);
            Assert.Equal(0, item.Done);
            if (mode == "covered")
                Assert.Null(item.TokenIds);
            else
                Assert.Equal(view.Tokens.Select(t => t.Id), item.TokenIds);
        }
        if (mode != "public")
            return;
        var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
        var board = saved.Board;
        board.Interaction.Carriers[board.Tokens[0].Id] = board.Figures.First().Id;
        var engine = new StoryEngine(saved, board, saved.Seq);
        var carried = Assert.Single(engine.VisibleGoals("p2", [.. board.Story!.Objectives], []).Progress!);
        Assert.Equal(0, carried.Done);
        Assert.Equal(board.Tokens[1].Id, Assert.Single(carried.TokenIds!));

        var fired = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        var after = await hero.View(view => view.Seq == fired.Seq, token);
        var progress = Assert.Single(after.Story!.Progress!);
        Assert.Equal(1, progress.Done);
        Assert.Equal(2, progress.Total);
        Assert.Equal(Assert.Single(after.Tokens).Id, Assert.Single(progress.TokenIds!));
    }

    [Fact]
    public async Task GoalsFollowDisclosureAndSurviveReload()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["trackers"] = JsonNode.Parse("""
                [{"id":"score","name":"进度","value":1},{"id":"reserve","name":"预备","value":1,"owner":"p1"}]
                """);
            script["objectives"] = JsonNode.Parse("""
                [{"id":"goal","seat":"p1","text":"守住仓库","progressKinds":["wounded","tracker"]}]
                """);
            script["events"]![0]!["story"]!["text"] = "守到第六轮";
            script["events"]![0]!["actions"] = JsonNode.Parse("""
                [{"type":"objective.set","objective":{"id":"goal","seat":"p1","audience":"all",
                  "text":"守住仓库","progressKinds":["wounded","tracker"]}}]
                """);
            script["results"] = JsonNode.Parse("""
                [{"id":"done","winner":"p1","story":{"text":"守住了"},"when":{"type":"any","conditions":[
                  {"type":"round","timing":"end","rounds":[6]},
                  {"type":"figure","state":"wounded","selector":{"heroes":true,"match":"all"}},
                  {"type":"all","conditions":[{"type":"tracker","id":"score","op":"gte","value":3},
                    {"type":"tracker","id":"reserve","op":"gte","value":2}]}]}}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            var before = await hero.Connect(room, "运输队", token);
            Assert.Equal(6, before.Story!.RoundLimit);
            Assert.False(before.Story.HasAllHeroesWoundedEnding);
            Assert.Null(before.Story.Progress);
            Assert.Null(before.Story.Script);
            var host = await officer.Join(room, "守卫", "p1", token);
            Verify(host);
            Assert.Contains(host.Story!.Script!.Tokens!, item => item.Ref == "crate" && item.Name.Length > 0);
            var fired = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
            Verify(await hero.View(view => view.Seq == fired.Seq, token));
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoined = new TableSession(restarted, heroId);
        Verify(await rejoined.Connect(room, "运输队", token));

        static void Verify(TableView view)
        {
            Assert.Equal(6, view.Story!.RoundLimit);
            Assert.True(view.Story.HasAllHeroesWoundedEnding);
            Assert.Null(view.Story.Progress![0].TrackerId);
            Assert.Equal("score", view.Story.Progress![1].TrackerId);
            Assert.Collection(view.Story.Progress!,
                item => Assert.Equal(("p1", "英雄负伤", 0, 2), (item.Seat, item.Label.Text, item.Done, item.Total)),
                item => Assert.Equal(("goal", "进度", 1, 3), (item.ObjectiveId, item.Label.Text, item.Done, item.Total)));
        }
    }

    [Theory]
    [InlineData("all", 4)]
    [InlineData("p1", null)]
    public async Task ChangedDeadlineRequiresPublicNotice(string audience, int? expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"]![0]!["audience"] = audience;
        script["events"]![0]!["story"]!["text"] = "三轮后结束";
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"完成"},"when":{"type":"any","conditions":[
              {"type":"all","conditions":[{"type":"not","condition":{"type":"event","eventId":"check"}},
                {"type":"round","timing":"end","rounds":[6]}]},
              {"type":"round","timing":"end","eventId":"check","roundOffset":3}]}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        Assert.Equal(6, (await hero.Connect(room, "运输队", token)).Story!.RoundLimit);
        await officer.Join(room, "守卫", "p1", token);
        var fired = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Equal(4, fired.Story!.RoundLimit);
        Assert.Equal(expected, (await hero.View(view => view.Seq == fired.Seq, token)).Story!.RoundLimit);
    }

    [Fact]
    public async Task HeroConnectionNeverReceivesUnrevealedStoryText()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        scenario["tokens"]![1]!["audience"] = "p1";
        package["tokens"]![0]!["name"] = "CrateFront";
        script["objectives"]!.AsArray().Add(JsonNode.Parse("""{"id":"guard-note","seat":"p1","text":"GuardObjective"}"""));
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["events"] = JsonNode.Parse("""
            [
              {"id":"private-tip","name":"GuardEventTitle","mode":"manual","audience":"p1","hint":{"text":"GuardPendingHint"},
                "when":{"type":"manual"},"story":{"text":"GuardEventText"}},
              {"id":"unreached","name":"LaterEventTitle","when":{"type":"round","timing":"start","rounds":[30]},
                "story":{"text":"LaterEventText"}},
              {"id":"radio","name":"收音机","when":{"type":"token","refs":["crate"],"state":"interacted","seat":"p2"},
                "story":{"text":"PublicRadioMessage"}}
            ]
            """);
        script["results"]![0]!["story"]!["text"] = "LaterResultText";
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        var hero = Guid.NewGuid().ToString();
        var roomId = await StoryEngineTests.Start(http, hero, token);
        await using var receiver = TableClient.ConnectTo(app);
        var messages = new List<JsonElement>();
        var pushes = Channel.CreateUnbounded<JsonElement>();
        receiver.On<JsonElement>("View", view => pushes.Writer.TryWrite(view));
        await receiver.StartAsync(token);
        var join = await receiver.InvokeAsync<JsonElement>("JoinRoom", roomId, hero, "英雄", token);
        messages.Add(join);
        Assert.Equal("巡视补给点", join.GetProperty("story").GetProperty("briefing").GetProperty("text").GetString());
        Assert.Single(join.GetProperty("tokens").EnumerateArray());
        var publicToken = join.GetProperty("tokens")[0];
        Assert.Equal(JsonValueKind.Null, publicToken.GetProperty("defId").ValueKind);

        await using var officer = new TableSession(app);
        var p1 = await officer.Join(roomId, "指挥官", "p1", token);
        Assert.NotNull(p1.Story?.Script);
        Assert.Equal("GuardPendingHint", Assert.Single(p1.Story.Pending!).Hint.Text);
        var hiddenToken = p1.Tokens.Single(item => item.FaceUp).Id;

        async Task<JsonElement> Do(object op)
        {
            var result = await receiver.InvokeAsync<JsonElement>("Do", op, token);
            messages.Add(result);
            return result;
        }

        async Task<JsonElement> View(long seq)
        {
            while (true)
            {
                var view = await pushes.Reader.ReadAsync(token);
                messages.Add(view);
                if (view.GetProperty("seq").GetInt64() == seq)
                    return view;
            }
        }

        var blocked = await Do(new { type = "story.trigger", eventId = "private-tip" });
        var missing = await Do(new { type = "story.trigger", eventId = "unknown" });
        Assert.Equal(missing.GetRawText(), blocked.GetRawText());
        Assert.False((await Do(new { type = "story.end", resultId = "done" })).GetProperty("ok").GetBoolean());
        Assert.Equal("找不到标记物", (await Do(new { type = "token.remove", tokenId = hiddenToken })).GetProperty("error").GetString());

        var privateAction = await officer.Do(new { type = "story.trigger", eventId = "private-tip" }, token);
        Assert.True(privateAction.Ok, privateAction.Error);
        var hiddenStep = await View(privateAction.Seq!.Value);
        var hiddenTarget = hiddenStep.GetProperty("undoTarget");
        Assert.False(hiddenTarget.TryGetProperty("seat", out _));
        Assert.False(hiddenTarget.TryGetProperty("batchId", out _));
        Assert.False(hiddenTarget.TryGetProperty("seq", out _));
        var officerView = await officer.View(view => view.Seq == privateAction.Seq, token);
        Assert.Equal("p1", officerView.UndoTarget?.Seat);
        Assert.Equal(officerView.UndoTarget?.Id, hiddenTarget.GetProperty("id").GetString());
        Assert.Equal("requested", (await officer.Do(new { type = "undo" }, token)).UndoStatus);
        var privateRequest = (await officer.View(v => v.UndoRequest != null, token)).UndoRequest!;
        Assert.Equal($"回到第 {privateAction.Seq} 步之前，上一步操作", privateRequest.Summary);
        var point = hiddenStep.GetProperty("undoPoints")[0];
        Assert.Equal(privateAction.Seq, point.GetProperty("seq").GetInt64());
        Assert.Equal(new[] { "id", "seq" }, point.EnumerateObject().Select(item => item.Name));
        Assert.True((await Do(new { type = "undo.answer", undoRequestId = privateRequest.RequestId, accept = false }))
            .GetProperty("ok").GetBoolean());
        var group = await Do(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" });
        var placed = await View(group.GetProperty("seq").GetInt64());
        var groupTarget = placed.GetProperty("undoTarget");
        var groupBatchId = groupTarget.GetProperty("batchId").GetString();
        var groupSeq = groupTarget.GetProperty("seq").GetInt64();
        Assert.Equal("p2", groupTarget.GetProperty("seat").GetString());
        Assert.Contains(placed.GetProperty("log").EnumerateArray(), item =>
            item.GetProperty("seq").GetInt64() == groupSeq &&
            item.TryGetProperty("batchId", out var batch) && batch.GetString() == groupBatchId);
        var staleUndo = await Do(new
        {
            type = "undo", undoTargetId = "missing",
            seq = placed.GetProperty("seq").GetInt64()
        });
        Assert.Equal("staleUndoTarget", staleUndo.GetProperty("code").GetString());
        var figureId = placed.GetProperty("figures")[0].GetProperty("id").GetString();
        var activated = await Do(new { type = "activation.start", groupId = placed.GetProperty("figures")[0].GetProperty("groupId").GetString(), figureId });
        Assert.True(activated.GetProperty("ok").GetBoolean());
        var interacted = await Do(new { type = "token.interact", tokenId = publicToken.GetProperty("id").GetString(), figureId });
        Assert.True(interacted.GetProperty("ok").GetBoolean());
        var revealed = await View(interacted.GetProperty("seq").GetInt64());
        Assert.Equal("PublicRadioMessage", revealed.GetProperty("story").GetProperty("events")[0].GetProperty("text").GetProperty("text").GetString());

        var opened = await Do(new { type = "door.toggle", doorId = "north" });
        Assert.True(opened.GetProperty("ok").GetBoolean());
        var doorView = await View(opened.GetProperty("seq").GetInt64());
        Assert.True(doorView.GetProperty("map").GetProperty("edges").EnumerateArray()
            .Single(edge => edge.GetProperty("id").GetString() == "v:6,4").GetProperty("open").GetBoolean());

        var undo = await Do(new { type = "undo", undoTargetId = doorView.GetProperty("undoTarget").GetProperty("id").GetString() });
        Assert.True(undo.GetProperty("ok").GetBoolean());
        var request = (await officer.View(v => v.UndoRequest?.Requester == "p2", token)).UndoRequest!;
        var accepted = await officer.Do(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, token);
        var nextTarget = (await View(accepted.Seq!.Value)).GetProperty("undoTarget");
        Assert.Equal(revealed.GetProperty("undoTarget").GetProperty("id").GetString(),
            nextTarget.GetProperty("id").GetString());

        foreach (var message in messages)
        {
            var payload = message.GetRawText();
            foreach (var hidden in new[] { "GuardObjective", "GuardEventTitle", "GuardPendingHint", "GuardEventText",
                     "LaterEventTitle", "LaterEventText", "LaterResultText", "CrateFront", hiddenToken })
                Assert.DoesNotContain(hidden, payload);
            if (message.TryGetProperty("story", out var story))
            {
                Assert.False(story.TryGetProperty("script", out _));
                Assert.False(story.TryGetProperty("pending", out _));
            }
        }
    }

    [Fact]
    public async Task EarlyRevealShowsOnlyTheSelectedSummaryAndLeavesTheEventAvailable()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"opening","name":"开场巡逻","when":{"type":"round","timing":"start","rounds":[1]},
                "earlyReveal":{"text":"首轮执行巡逻。"}},
              {"id":"check","name":"清点补给","mode":"manual","audience":"p1","when":{"type":"manual"},
                "hint":{"text":"密令：按顺序检查。"},"story":{"text":"密令：记录暗格。"},
                "earlyReveal":{"text":"第二轮可清点补给，完成后发出确认信号。"}},
              {"id":"later","name":"后续巡查","when":{"type":"round","timing":"start","rounds":[5]},
                "earlyReveal":{"text":"第五轮开始巡查。"}},
              {"id":"private","name":"密令","when":{"type":"round","timing":"start","rounds":[6]}}
            ]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"early-report","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
              "mode":"script","timing":["round.start"],"conditions":{"type":"round","round":2},
              "operations":[{"type":"revealStoryEvent"}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "round.end" }, token);

        async Task<TableView> Reveal()
        {
            var pending = await officer.Apply(new { type = "round.statusDone" }, token);
            var choice = pending.Action.Choice!;
            Assert.Equal(new[] { "check", "later" }, choice.Options!.Select(option => option.Id));
            var heroPending = await hero.View(view => view.Seq == pending.Seq, token);
            Assert.True(heroPending.Action.Choice?.Options is null or []);
            Assert.Null(heroPending.Story!.RevealedEvents);
            return await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "check", pending.Seq, requestId = Guid.NewGuid() }, token);
        }

        var revealed = await Reveal();
        var heroRevealed = await hero.View(view => view.Story?.RevealedEvents is not null, token);
        var information = Assert.Single(heroRevealed.Story!.RevealedEvents!);
        Assert.Equal("check", information.Id);
        Assert.Equal(revealed.Seq, information.Seq);
        Assert.Equal("清点补给", information.Title.Text);
        Assert.Equal("第二轮可清点补给，完成后发出确认信号。", information.Text.Text);
        Assert.Null(heroRevealed.Story.Script);
        Assert.DoesNotContain(revealed.Story!.Events, item => item.Id == "check");

        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Story!.RevealedEvents);
        await Reveal();
        var triggered = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
        Assert.Contains(triggered.Story!.Events, item => item.Id == "check");
    }

    [Fact]
    public async Task RemovalReasonMatchesOnlyTheSuppliedReason()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"claimed","name":"收到补给","story":{"text":"收到补给"},"when":{"type":"token","refs":["crate"],"state":"removed","reason":"claimed","seat":"p2"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var joined = await hero.Connect(roomId, "英雄", token);
        var tokenId = joined.Tokens[0].Id;

        Assert.False((await hero.Do(new { type = "token.remove", tokenId, reason = "other" }, token)).Ok);
        var removed = await hero.Apply(new { type = "token.remove", tokenId }, token);
        Assert.Empty(removed.Story!.Events);
        await hero.Apply(new { type = "undo" }, token);
        var claimed = await hero.Apply(new
        {
            type = "token.remove", tokenId, reason = "claimed", correction = "  补记上次拿取  "
        }, token);
        Assert.Equal("claimed", Assert.Single(claimed.Story!.Events).Id);
        // 暗面操作日志仅指挥官方可见。
        await using var officer = new TableSession(app);
        var p1 = await officer.Join(roomId, "指挥官", "p1", token);
        Assert.Contains(p1.Log, entry => entry.Seq == claimed.Seq && entry.Text.Contains("拿取标记物"));
        Assert.DoesNotContain(claimed.Log, entry => entry.Text.Contains("拿取标记物"));
        foreach (var view in new[] { p1, claimed })
            Assert.Single(view.Log, entry => entry.Seq == claimed.Seq && entry.Text.EndsWith("手动修正，理由：补记上次拿取"));
        foreach (var (reason, verb) in new[] { ("removed", "移除"), ("destroyed", "摧毁"), ("disarmed", "拆除") })
        {
            await hero.Apply(new { type = "undo" }, token);
            var result = await hero.Apply(new { type = "token.remove", tokenId, reason }, token);
            var officerView = await officer.View(view => view.Seq == result.Seq, token);
            Assert.Contains(officerView.Log, entry => entry.Seq == result.Seq && entry.Text.Contains($"{verb}标记物"));
        }
    }

    // 指挥官方主持剧本，看得到写给英雄方的事件。only:p2 连指挥官方也瞒住。
    [Theory]
    [InlineData("p2", true)]
    [InlineData("only:p2", false)]
    public async Task PrivateHeroEventIsHiddenFromTheOfficerOnlyWhenMarked(string audience, bool officerSees)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["actions"] = JsonNode.Parse("""[{"type":"token.assign","refs":["crate"],"defIds":["beacon"]}]""");
        script["events"] = JsonNode.Parse("""
            [
              {"id":"seen-beacon","name":"箱底是信号灯","when":{"type":"all","conditions":[
                  {"type":"token","refs":["crate"],"state":"interacted","seat":"p2"},
                  {"type":"token","refs":["crate"],"state":"present","defId":"beacon"}]},
                "choice":{"seat":"p2","options":["keep"],"optional":true}},
              {"id":"keep","name":"收下信号灯","mode":"manual","when":{"type":"manual"},"hint":{"text":"收下"},
                "actions":[{"type":"token.remove","ref":"crate","reason":"claimed"}]}
            ]
            """);
        script["events"]![0]!["audience"] = audience;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var joined = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        var crate = joined.Tokens.Single(item => !item.FaceUp);
        var figureId = joined.Figures.First(figure => figure.Owner == "p2").Id;

        var interact = new { type = "token.interact", tokenId = crate.Id, figureId };
        Assert.Equal("先让一个单位行动", (await hero.Do(interact, token)).Error);
        await hero.Apply(new { type = "activation.start", groupId = joined.Figures.Single(f => f.Id == figureId).GroupId, figureId }, token);
        var pending = await hero.Apply(interact, token);
        // 只有英雄方看得到的事件要标出来，前端单独显示。
        Assert.Equal(officerSees ? null : "p2", Assert.Single(pending.Story!.Events, item => item.Id == "seen-beacon").OnlySeat);
        Assert.Contains(pending.Log, entry => entry.Text.Contains("箱底是信号灯"));
        var choice = pending.Action.Choice!;
        var watched = await officer.View(view => view.Seq == pending.Seq, token);
        Assert.Equal(officerSees, watched.Story!.Events.Any(item => item.Id == "seen-beacon"));
        Assert.Equal(officerSees, watched.Log.Any(entry => entry.Text.Contains("箱底是信号灯")));
        Assert.True(watched.Action.Choice?.Options is null or []);

        var kept = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = choice.Options!.First(option => option.Id != "$skip").Id, pending.Seq, requestId = Guid.NewGuid() }, token);
        Assert.Contains(kept.Story!.Events, item => item.Id == "keep");
        var after = await officer.View(view => view.Seq == kept.Seq, token);
        Assert.Contains(after.Story!.Events, item => item.Id == "keep");
        Assert.DoesNotContain(after.Tokens, item => item.Id == crate.Id);
    }

    // 标题也会透露内容：英雄方看不到任何内容的事件，连标题都不发。私下的计数器同样只发给归属方。
    [Fact]
    public async Task EventsWithNothingForTheHeroesStayWithTheOfficer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["trackers"] = JsonNode.Parse(
            """[{"id":"ambush","name":"埋伏","owner":"p1","value":0},{"id":"alarm","name":"警报","value":0}]""");
        script["events"] = JsonNode.Parse("""
            [
              {"id":"code","name":"暗号是蓝色","when":{"type":"round","timing":"end"}},
              {"id":"count","name":"增加埋伏","when":{"type":"round","timing":"end"},
                "actions":[{"type":"tracker.adjust","id":"ambush","delta":1}]},
              {"id":"siren","name":"拉响警报","when":{"type":"round","timing":"end"},
                "actions":[{"type":"tracker.adjust","id":"ambush","delta":1},{"type":"tracker.adjust","id":"alarm","delta":1}]},
              {"id":"trap","name":"触发陷阱","when":{"type":"round","timing":"end"},
                "actions":[{"type":"figure.adjust","chooseSeat":"p1","selector":{"seat":"p2"},"damage":1}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var joined = await hero.Connect(room, "运输队", token);
        Assert.DoesNotContain(joined.Trackers, tracker => tracker.Id == "ambush");
        Assert.Contains(joined.Trackers, tracker => tracker.Id == "alarm");
        Assert.Contains(joined.Trackers, tracker => tracker.Id == "threat");
        var started = await officer.Join(room, "守卫", "p1", token);
        Assert.Contains(started.Trackers, tracker => tracker.Id == "ambush");
        await hero.Apply(new { type = "round.end" }, token);
        var pending = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, pending.Trackers.Single(tracker => tracker.Id == "ambush").Value);
        Assert.Equal(["code", "count", "siren", "trap"], pending.Story!.Events.Select(item => item.Id).Order());

        // 陷阱还没选完，英雄方看不到标题。
        var waiting = await hero.View(view => view.Seq == pending.Seq && view.Trackers.Any(tracker => tracker.Id == "alarm" && tracker.Value == 1), token);
        AssertHero(waiting, "siren");

        var choice = pending.Action.Choice!;
        var done = await officer.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = choice.Options![0].Id,
            pending.Seq, requestId = Guid.NewGuid() }, token);
        Assert.Single(done.Log, entry => entry.Text.Contains("触发陷阱"));
        var after = await hero.View(view => view.Story!.Events.Any(item => item.Id == "trap"), token);
        AssertHero(after, "siren", "trap");
        var title = Assert.Single(after.Log, entry => entry.Text.Contains("触发陷阱"));
        Assert.Contains("伤害", after.Log.SkipWhile(entry => entry != title).ElementAt(1).Text);

        // 指挥官方手动改私下的计数器，日志也不给英雄方看。
        var adjusted = await officer.Apply(new { type = "tracker.adjust", trackerId = "ambush", delta = 1 }, token);
        Assert.Contains(adjusted.Log, entry => entry.Text.Contains("埋伏"));
        AssertHero(await hero.View(view => view.Seq == adjusted.Seq, token), "siren", "trap");
        Assert.False((await hero.Do(new { type = "tracker.adjust", trackerId = "ambush", delta = 1 }, token)).Ok);

        // 重新进房和撤销后也一样。
        await using (var again = new TableSession(app, hero.PlayerId))
            AssertHero(await again.Connect(room, "运输队", token), "siren", "trap");
        await officer.Apply(new { type = "undo" }, token);
        var undone = await officer.Apply(new { type = "undo" }, token);
        AssertHero(await hero.View(view => view.Seq == undone.Seq, token));

        static void AssertHero(TableView view, params string[] events)
        {
            Assert.Equal(events, view.Story!.Events.Select(item => item.Id).Order());
            Assert.DoesNotContain(view.Trackers, tracker => tracker.Id == "ambush");
            Assert.DoesNotContain(view.Log, entry => entry.Text.Contains("暗号") || entry.Text.Contains("埋伏"));
        }
    }

    // 剧本内部用的计数器照样参与判断，但两边都看不到它，变动也不进记录。任务自己的效果不记在哪一方名下。
    [Fact]
    public async Task HiddenTrackersDriveTheStoryWithoutReachingEitherSeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["script"]!["setup"]!["trackers"] = JsonNode.Parse(
            """[{"id":"latch","name":"门闩","value":0,"hidden":true},{"id":"alarm","name":"警报","value":0}]""");
        scenario["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"unlock","name":"换岗","when":{"type":"round","timing":"end"},
                "actions":[{"type":"tracker.set","id":"latch","value":1},{"type":"tracker.adjust","id":"latch","delta":1}]},
              {"id":"siren","name":"拉响警报","when":{"type":"tracker","id":"latch","op":"eq","value":2},
                "actions":[{"type":"tracker.adjust","id":"alarm","delta":1}]}
            ]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"bell","schemaVersion":1,"name":"警铃","source":{"kind":"scenario","ref":""},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"siren"},
              "operations":[
                {"type":"resource","target":"p1","resourceId":"latch","delta":3},
                {"type":"resource","target":"p1","resourceId":"alarm","delta":2}
              ]}]
            """);
        package["effects"]![0]!["source"]!["ref"] = scenario["id"]!.GetValue<string>();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        AssertHidden(await hero.Connect(room, "运输队", token));
        AssertHidden(await officer.Join(room, "守卫", "p1", token));
        await hero.Apply(new { type = "round.end" }, token);
        var done = await officer.Apply(new { type = "round.statusDone" }, token);
        AssertHidden(done);
        Assert.Equal(3, done.Trackers.Single(tracker => tracker.Id == "alarm").Value);
        Assert.Contains(done.Log, entry => entry.Text.StartsWith("「警铃」生效", StringComparison.Ordinal));

        // 只动了内部计数器的事件，指挥官方留着触发记录，没有动作说明。英雄方收不到。
        Assert.Empty(done.Story!.Events.Single(item => item.Id == "unlock").Actions);
        var seen = await hero.View(view => view.Seq == done.Seq, token);
        AssertHidden(seen);
        Assert.Equal(["siren"], seen.Story!.Events.Select(item => item.Id));

        Assert.False((await officer.Do(new { type = "tracker.adjust", trackerId = "latch", delta = 1 }, token)).Ok);
        Assert.False((await hero.Do(new { type = "tracker.set", trackerId = "latch", value = 0 }, token)).Ok);

        static void AssertHidden(TableView view)
        {
            Assert.DoesNotContain(view.Trackers, tracker => tracker.Id == "latch");
            Assert.DoesNotContain(view.Log, entry => entry.Text.Contains("门闩"));
        }
    }

    // 地图按计数器的数值画地形，引用的计数器不能藏起来。
    [Theory]
    [InlineData("terrain", true)]
    [InlineData("edge", true)]
    [InlineData("terrain", false)]
    public async Task MapsCannotDependOnHiddenTrackers(string where, bool hidden)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var map = package["maps"]!.AsArray().Single(item => (string)item!["id"]! == (string)scenario["mapId"]!)!;
        scenario["script"]!["setup"]!["trackers"] = new JsonArray(new JsonObject
            { ["id"] = "flood", ["name"] = "水位", ["value"] = 0, ["hidden"] = hidden });
        if (where == "terrain")
            map["terrainOverrides"] = JsonNode.Parse("""[{"cells":[[1,1]],"terrain":"~","trackerId":"flood","minValue":1}]""");
        else
            map["edges"] = JsonNode.Parse(
                """[{"id":"h:1,1","kind":"impassable","passThrough":[{"trackerId":"flood","minValue":1}]}]""");
        using var imported = await StoryDataTests.Import(http, package);
        var text = await imported.Content.ReadAsStringAsync();
        Assert.True(imported.IsSuccessStatusCode != hidden, text);
        if (hidden)
            Assert.Contains("不给玩家看的计数器", text);
    }
}

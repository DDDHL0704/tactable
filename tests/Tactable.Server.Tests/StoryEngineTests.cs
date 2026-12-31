using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryEngineTests
{
    [Fact]
    public async Task PrivateThreatPaymentsKeepBothEntriesEvenAtZeroNetChange()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"resupply","name":"补给调配","when":{"type":"manual"},"mode":"manual","audience":"p1",
              "hint":{"text":"核对补给"},"actions":[{"type":"tracker.adjust","id":"threat","delta":3},
                {"type":"tracker.adjust","id":"threat","delta":-1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        await officer.Apply(new { type = "tracker.set", trackerId = "threat", value = 19 }, token);
        var result = await officer.Apply(new { type = "story.trigger", eventId = "resupply" }, token);
        var entries = result.Log.Where(line => line.Seq == result.Seq).SelectMany(line => line.Changes ?? [])
            .Where(change => change.Kind == "balance").OrderBy(change => change.Order).ToArray();
        Assert.Equal(new double?[] { 19, 20 }, entries.Select(change => change.Before));
        Assert.Equal(new double?[] { 20, 19 }, entries.Select(change => change.After));
        Assert.Equal(new double?[] { 1, -1 }, entries.Select(change => change.Delta));
        Assert.True(entries[0].Order < entries[1].Order);
        Assert.All(entries, entry =>
        {
            Assert.Equal("p1", entry.Seat);
            Assert.Equal("threat", entry.Resource);
            Assert.NotNull(entry.SourceLabel);
        });
        var other = await hero.View(view => view.Seq == result.Seq, token);
        Assert.Empty(other.Log.Where(line => line.Seq == result.Seq).SelectMany(line => line.Changes ?? []));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    public async Task OneEndingDistinguishesDefeatFromTimeout(bool defeat, int? collected = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["x"] = 3;
        scenario["tokens"]![0]!["y"] = 3;
        var script = scenario["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"courier","unitDefId":"p2-unit-3","seat":"p2","reserve":true}]
            """);
        script["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"figure.replace","groupRef":"courier","sourceTokenRef":"crate","owner":"p2"}]
            """);
        script["events"] = new JsonArray();
        script["objectives"] = JsonNode.Parse("""[{"id":"stop","seat":"p1","audience":"all","text":"拦截信使"}]""");
        script["results"] = JsonNode.Parse("""
            [{"id":"stop","winner":"p1","story":{"text":"任务结束"},"when":{"type":"any","conditions":[
                {"type":"any","conditions":[
                  {"type":"figure","selector":{"groupRef":"courier"},"state":"defeated"},
                  {"type":"tracker","id":"threat","op":"gte","value":99}]},
                {"type":"round","timing":"end","rounds":[1]}]}}]
            """);
        if (collected.HasValue)
        {
            script["setup"]!["trackers"] = JsonNode.Parse("""[{"id":"collected","name":"已收集","value":0}]""");
            script["setup"]!["trackers"]![0]!["value"] = collected.Value;
            script["objectives"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"gather","seat":"p2","audience":"all","text":"收集","progressKinds":["tracker"]}
                """));
            script["results"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"gather","winner":"p2","story":{"text":"收齐"},"when":{"type":"all","conditions":[
                    {"type":"round","timing":"end","rounds":[1]},
                    {"type":"tracker","id":"collected","op":"gte","value":1}]}}
                """));
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var view = await hero.Connect(room, "运输队", token);
        await using var officer = new TableSession(app);
        await officer.Join(room, "守卫", "p1", token);
        var id = Assert.Single(view.Figures, f => f.Owner == "p2" && f.X == 3 && f.Y == 3).Id;
        Assert.Equal(id, view.Story!.ProtectedFigureId);
        Assert.False(view.Story.HasAllHeroesWoundedEnding);
        var group = view.Groups.Single(g => g.FigureIds.Contains(id));
        if (defeat)
            view = await hero.Apply(new { type = "figure.defeat", figureId = id }, token);
        else
        {
            await hero.Apply(new { type = "round.end" }, token);
            view = await officer.Apply(new { type = "round.statusDone" }, token);
        }
        if (defeat)
            Assert.Equal($"{group.Label}被击败", view.Story!.Result!.ReasonText);
        else
            Assert.Equal(collected == 0 ? "第 1 轮结束，英雄方未完成目标：收集" : "第 1 轮结束", view.Story!.Result!.ReasonText);
    }

    [Fact]
    public async Task InsertedMoveRevealsAdjacentRegionAndUndoHidesIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"]!.AsArray().Clear();
        script["regions"]!.AsArray().Add(JsonNode.Parse(
            """{"id":"hidden","name":"隐藏区","cells":[[2,2]],"hidden":true}"""));
        package["maps"]![0]!["edges"] = new JsonArray();
        package["effects"] = JsonNode.Parse("""
            [{"id":"scout","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var created = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var group = created.Groups[^1];
        var figureId = group.FigureIds[0];
        await hero.Apply(new { type = "figure.move", figureId, x = 1, y = 0, reason = "布置棋子" }, token);
        var pending = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal('_', pending.Map.Terrain[2][2]);
        var moved = await hero.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice!.Id,
            optionId = "cell:1:1", seq = pending.Seq, requestId = "scout" }, token);
        Assert.NotEqual('_', moved.Map.Terrain[2][2]);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal('_', undone.Map.Terrain[2][2]);
    }

    [Theory]
    [InlineData("p1", "p2", false)]
    [InlineData("p2", "p1", false)]
    [InlineData("p1", "p2", true)]
    [InlineData("p2", "p1", true)]
    public async Task OnlyConfiguredSeatCanOpenStoryDoorAndTriggerItsEvent(string allowedSeat, string deniedSeat, bool missionRule)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse($$"""
            [{"id":"north","edgeIds":["v:6,4"],"locked":true,"openSeats":["{{allowedSeat}}"]}]
            """);
        if (missionRule)
        {
            // The mission rule takes precedence over the door's older seat list.
            script["doors"]![0]!["openSeats"]![0] = JsonValue.Create(deniedSeat);
            var actor = allowedSeat == "p1"
                ? """{"seat":"p1","unitDefId":"p1-unit-1"}"""
                : """{"seat":"p2","hero":true}""";
            script["interactions"] = JsonNode.Parse($$"""
                [{"id":"open-north","target":{"kind":"door","ref":"north"},
                  "actor":{{actor}} }]
                """);
        }
        script["events"] = JsonNode.Parse("""
            [{"id":"open","name":"北门开启","story":{"text":"北门开启"},"when":{"type":"door","state":"opened","doorId":"north","count":1},
              "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        await guard.Join(roomId, "守卫", "p1", token);
        var heroFigure = initial.Figures.First(figure => figure.Owner == "p2");
        var created = await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var guardFigure = created.Figures.First(figure => figure.Owner == "p1");
        await hero.Apply(new { type = "figure.move", figureId = heroFigure.Id, x = 5, y = 4, reason = "布置棋子" }, token);
        await guard.Apply(new { type = "figure.move", figureId = guardFigure.Id, x = 6, y = 4, reason = "布置棋子" }, token);

        var (allowed, denied, opener, observer) = allowedSeat == "p1"
            ? (guard, hero, guardFigure, heroFigure) : (hero, guard, heroFigure, guardFigure);
        await denied.Apply(new { type = "activation.passTurn", seat = deniedSeat, reason = "验证双方开门权限" }, token);
        var deniedView = await denied.Apply(new { type = "activation.start", groupId = observer.GroupId }, token);
        Assert.Equal(missionRule ? deniedSeat : allowedSeat, Assert.Single(Assert.Single(deniedView.Story!.Doors).OpenSeats!));
        Assert.DoesNotContain("north", Assert.Single(deniedView.Action.Available, option => option.Type == "interact").TargetIds!);
        var target = new { kind = "door", id = "north" };
        Assert.Equal(missionRule ? "当前棋子不符合互动条件" : "本方不能打开这扇门",
            (await denied.Do(new { type = "interact", figureId = observer.Id, target }, token)).Error);
        await denied.Apply(new { type = "activation.end" }, token);

        var active = await allowed.Apply(new { type = "activation.start", groupId = opener.GroupId }, token);
        Assert.Contains("north", Assert.Single(active.Action.Available, option => option.Type == "interact").TargetIds!);
        Assert.Equal("请用互动行动开门", (await allowed.Do(new { type = "door.toggle", doorId = "north" }, token)).Error);
        var opened = await allowed.Apply(new { type = "interact", figureId = opener.Id, target }, token);
        Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.Equal(1, opened.Action.ActionsLeft);
        var storyEvent = Assert.Single(opened.Story!.Events, entry => entry.Id == "open");
        Assert.Contains(opened.Log, entry => entry.Text.Contains("门的状态满足条件") && entry.Text.Contains("北门开启"));
        if (allowedSeat == "p2")
            Assert.DoesNotContain(storyEvent.Actions, text => text.Contains("增加 1 点威胁，0 → 1"));
        var guardView = allowedSeat == "p1" ? opened : await guard.View(view => view.Seq == opened.Seq, token);
        var guardEvent = Assert.Single(guardView.Story!.Events, entry => entry.Id == "open");
        Assert.Contains(guardEvent.Actions, text => text.Contains("增加 1 点威胁，0 → 1"));

        var restored = await allowed.Apply(new { type = "undo" }, token);
        Assert.False(Assert.Single(restored.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.Equal(2, restored.Action.ActionsLeft);
        Assert.DoesNotContain(restored.Story!.Events, entry => entry.Id == "open");
    }

    [Fact]
    public async Task OpeningRoundCountsCarriedCardsBeforeStoryAndStatusEvents()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        var count = JsonNode.Parse("""{"zoneId":"p1-play","cardDefIds":["class-start"],"multiplier":2}""")!;
        script["setup"]!["round"] = 3;
        script["setup"]!["roundCardCount"] = count;
        script["setup"]!["actions"] = JsonNode.Parse("""
            [
              {"type":"tracker.set","id":"threat-level","value":3},
              {"type":"tracker.adjust","id":"threat-level"}
            ]
            """);
        script["setup"]!["actions"]![1]!["cardCount"] = count.DeepClone();
        script["events"] = JsonNode.Parse("""
            [
              {"id":"start","name":"步兵就位","when":{"type":"round","timing":"start","rounds":[5]},
                "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"end","name":"升级警戒","when":{"type":"round","timing":"end","rounds":[5]},
                "actions":[{"type":"tracker.adjust","id":"threat-level","delta":1}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给路线", packageId = "story-test", storybookId = "depot", seat = "p1",
            sides = new { p1 = side, p2 = side }, heroes = StoryDataTests.Heroes()
        }, token);
        created.EnsureSuccessStatusCode();
        var campaignId = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var path = $"/api/campaigns/{campaignId}";
        using var prepared = await http.PostAsJsonAsync($"{path}/preparation/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        prepared.EnsureSuccessStatusCode();
        var store = app.Services.GetRequiredService<CampaignStore>();
        var campaign = store.Prepare(campaignId, Guid.Parse(officer.PlayerId), 1, "test.reward",
            (state, _) => state with
            {
                OwnedCards = [.. state.OwnedCards, new("hidden", "class-start", "p1", null, "reward", "owner")]
            });

        using var room = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "补给任务", mode = "campaign", campaignId, missionId = "first", campaign.Version
        }, token);
        room.EnsureSuccessStatusCode();
        var roomId = (string)(await room.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        var first = await officer.Connect(roomId, "守卫", token);
        Assert.Equal("p1", first.You);
        Assert.Equal(5, first.Round);
        Assert.Equal(5, first.Trackers.Single(item => item.Id == "threat-level").Value);
        Assert.Equal(1, first.Trackers.Single(item => item.Id == "threat").Value);

        await hero.Join(roomId, "运输队", "p2", token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal(5, status.Round);
        Assert.Equal(6, status.Trackers.Single(item => item.Id == "threat").Value);
        var advanced = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(6, advanced.Round);
        Assert.Equal(6, advanced.Trackers.Single(item => item.Id == "threat-level").Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(4, 1)]
    [InlineData(2, 3, true)]
    public async Task OpeningRoundUsesRegisteredHeroCount(int heroCount, int firstRound, bool throughEvent = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["round"] = 1;
        script["setup"]!["roundByHeroCount"] = JsonNode.Parse("""{"2":3,"3":2}""");
        script["events"] = JsonNode.Parse("""
            [
              {"id":"arrive","name":"巡查员就位","story":{"text":"巡查员就位"},"when":{"type":"round","timing":"start","rounds":[3]},
                "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]}
            ]
            """);
        script["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p1","when":{"type":"round","timing":"end","rounds":[3]},
              "story":{"text":"巡查结束"}}]
            """);
        if (throughEvent)
        {
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"deadline","name":"轮末","story":{"text":"守候结束"},
                 "when":{"type":"round","timing":"end","rounds":[3]}}
                """));
            script["results"]![0]!["when"] = JsonNode.Parse("""{"type":"event","eventId":"deadline","timing":"ever"}""");
        }
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token, heroCount);
        var view = await hero.Connect(roomId, "运输队", token);
        Assert.Equal(firstRound, view.Round);
        Assert.Equal(heroCount, view.Groups.Count(group => group.Owner == "p2"));

        await using var officer = new TableSession(app);
        await officer.Join(roomId, "守卫", "p1", token);
        for (var round = firstRound; round <= 3; round++)
        {
            Assert.Equal(round, view.Round);
            Assert.Equal(round == 3, view.Story!.Events.Any(entry => entry.Id == "arrive"));
            await hero.Apply(new { type = "round.end" }, token);
            var afterStatus = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal(round == 3 ? "done" : null, afterStatus.Story!.Result?.Id);
            Assert.Equal(round == 3 ? "roundLimit" : null, afterStatus.Story.Result?.Reason);
            if (round == 3)
                Assert.Null(afterStatus.ThreatPerRound);
            Assert.False(afterStatus.StatusEnding);
            if (round < 3)
                view = await hero.View(next => next.Seq == afterStatus.Seq, token);
        }
    }

    [Fact]
    public async Task OpeningRoundCascadeAndUndoKeepStoryAndBoardInOneBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""[{"id":"depot","name":"仓库","cells":[[1,1],[2,1],[3,1]]}]""");
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["setup"]!["round"] = 2;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["events"] = JsonNode.Parse("""
            [
              {"id":"start","name":"就位","when":{"type":"round","timing":"start","rounds":[2]},
                "actions":[{"type":"tracker.adjust","id":"threat","delta":1}]},
              {"id":"status","name":"检查","when":{"type":"round","timing":"statusStart","rounds":[2]},
                "actions":[{"type":"door.set","doorId":"north","state":"open"}]},
              {"id":"open","name":"北门开启","story":{"text":"北门开启"},"when":{"type":"door","state":"opened","doorId":"north","count":1},
                "actions":[{"type":"deploy","groupRef":"guard"},{"type":"event.run","eventId":"uncover"}]},
              {"id":"uncover","name":"补给到达","when":{"type":"event","eventId":"open","timing":"now"},
                "actions":[{"type":"token.flip","ref":"crate"}]},
              {"id":"end","name":"补给齐全","when":{"type":"all","conditions":[
                {"type":"round","timing":"end","rounds":[2]},{"type":"tracker","id":"threat","op":"eq","value":3}]},
                "actions":[{"type":"mission.end","resultId":"done"}]}
            ]
            """);
        package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 3;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var first = await hero.Connect(roomId, "英雄", token);
        Assert.DoesNotContain(first.Groups, group => group.Owner == "p1");
        Assert.Equal(2, first.Round);
        Assert.Equal(1, first.Trackers.Single(item => item.Id == "threat").Value);
        Assert.Equal(3, first.Trackers.Single(item => item.Id == "threat-level").Value);
        Assert.Equal("暗面标记", first.Tokens[0].Label);

        await using var officer = new TableSession(app);
        await officer.Join(roomId, "守卫", "p1", token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal(2, status.Round);
        Assert.Equal("status", status.Phase);
        Assert.Null(status.Story?.Result);
        Assert.Equal(4, status.Trackers.Single(item => item.Id == "threat").Value);
        Assert.True(status.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Single(status.Groups, group => group.Owner == "p1");
        Assert.Equal(new int?[] { 1, 2, 3 }, status.Figures.Where(figure => figure.Owner == "p1").Select(figure => figure.X));
        Assert.True(status.Tokens[0].FaceUp);
        var deployed = await officer.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -1 }, token);
        Assert.Null(deployed.Story?.Result);
        var ended = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, ended.Round);
        Assert.Equal("done", ended.Story?.Result?.Id);
        Assert.Contains(ended.Log, entry => entry.Seq == ended.Seq && entry.Text.Contains("任务结束"));
        Assert.False((await hero.Do(new { type = "round.end" }, token)).Ok);
        var reopened = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal("status", reopened.Phase);
        Assert.Null(reopened.Story?.Result);
        Assert.Equal(deployed.Trackers, reopened.Trackers);
        Assert.All(reopened.Log.Where(entry => entry.Seq == ended.Seq), entry => Assert.True(entry.Undone));
        await hero.Apply(new { type = "undo" }, token);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal("activation", undone.Phase);
        Assert.Equal(first.Trackers, undone.Trackers);
        Assert.Equal(first.Tokens, undone.Tokens);
        Assert.Equal(first.Map.Edges, undone.Map.Edges);
        Assert.DoesNotContain(undone.Groups, group => group.Owner == "p1");
        var replayed = await hero.Apply(new { type = "round.end" }, token);
        Assert.Single(replayed.Groups, group => group.Owner == "p1");
    }

    [Theory]
    [InlineData("repair")]
    [InlineData("special")]
    [InlineData("interact")]
    [InlineData("attack")]
    [InlineData("move")]
    [InlineData("pass")]
    [InlineData("special", "moveAttackSpecial")]
    [InlineData("move", "moveAttackSpecial")]
    [InlineData("attack", "moveAttackSpecial")]
    [InlineData("pass", "moveAttackSpecial")]
    [InlineData("special", "attackSpecial")]
    [InlineData("attack", "attackSpecial")]
    [InlineData("pass", "attackSpecial")]
    public async Task RoundEndGeneralActionFinishesBeforeTheRoundAdvances(string action, string kind = "general")
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["doors"] = JsonNode.Parse("""
            [{"id":"north","edgeIds":["v:6,4"],"locked":true,"openSeats":["p1"]}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"patrol","name":"夜巡","when":{"type":"round","timing":"end","rounds":[1]}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"patrol","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"patrol"},
              "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"general","points":1}]},
             {"id":"double-strike","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],"name":"连续射击",
              "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
              "cost":{"type":"action","amount":1,"countsAsAttack":true},"limits":{"perActivation":1},
              "operations":[{"type":"extraAttack","attacker":{"kind":"self"},"storeAs":"first","requireCandidate":true},
                            {"type":"extraAttack","attacker":{"kind":"self"},"excludeTargetRef":"first.target"}]},
             {"id":"two-action-cost","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["effect.activate"],
              "cost":{"type":"action","amount":2},
              "operations":[{"type":"extraAttack","attacker":{"kind":"self"}}]}]
            """);
        package["effects"]![0]!["operations"]![0]!["actionKind"] = kind;
        if (action == "repair")
            package["effects"]![1] = JsonNode.Parse("""
                {"id":"mend","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                 "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                 "operations":[{"type":"choose","choiceId":"patient","required":true,"prompt":"修理谁？",
                   "source":{"kind":"range","range":1,"relation":"ally","includeSelf":true,"objectKind":"figure"}},
                   {"type":"recover","resource":"damage","amount":1,"target":{"kind":"context","selector":"choice.patient"}}]}
                """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var enemies = initial.Figures.Where(figure => figure.Owner == "p2").Take(2).ToArray();
        Assert.Equal(2, enemies.Length);
        await hero.Apply(new { type = "figure.move", figureId = enemies[0].Id, x = 7, y = 3, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "figure.move", figureId = enemies[1].Id, x = 6, y = 3, reason = "布置棋子" }, token);
        var created = await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = created.Groups[^1].FigureIds[0];
        await guard.Apply(new { type = "figure.move", figureId, x = 6, y = 4, reason = "布置棋子" }, token);
        if (action == "repair")
            await guard.Apply(new { type = "figure.adjust", figureId, damage = 1, reason = "受损" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        var table = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(1, table.Round);
        Assert.Equal("action.inserted", table.Action.Choice!.Kind);
        Assert.Null(table.Activation);
        var options = table.Action.Choice.Options!;
        var special = Assert.Single(options, option => option.Id.StartsWith("effect:", StringComparison.Ordinal));
        if (action == "repair")
        {
            Assert.Equal([figureId], special.TargetIds);
            Assert.Contains(options, o => o.Id == "attack");
            object Select(string targetId) => new { type = "choice.resolve", choiceId = table.Action.Choice!.Id,
                optionId = special.Id, targetId, table.Seq, requestId = Guid.NewGuid().ToString("N") };
            Assert.False((await guard.Do(Select(enemies[0].Id), token)).Ok);
            var done = await guard.Apply(Select(figureId), token);
            Assert.Null(done.Action.Choice);
            Assert.Equal(table.Seq, done.Seq);
            Assert.Equal(2, done.Round);
            Assert.Equal(0, done.Figures.Single(f => f.Id == figureId).Damage);
            Assert.Equal(1, (await guard.Apply(new { type = "undo" }, token)).Figures.Single(f => f.Id == figureId).Damage);
            return;
        }
        Assert.Contains("double-strike", special.Id);
        Assert.Equal(kind == "general", options.Any(option => option.Id == "interact"));
        Assert.Equal(kind != "attackSpecial", options.Any(option => option.Id.StartsWith("cell:", StringComparison.Ordinal)));
        Assert.DoesNotContain(options, option => option.Id == "rest");
        var selected = action switch { "special" => special.Id, "move" => "cell:6:5", _ => action };
        table = await Resolve(guard, table, selected);

        for (var step = 0; table.Action.Choice is { } choice && step < 15; step++)
        {
            Assert.Equal(1, table.Round);
            var choiceOption = choice.Options!.FirstOrDefault(item => item.Id == "finish") ?? choice.Options![0];
            table = await Resolve(guard, table, choiceOption.Id);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(2, table.Round);
        Assert.Null(table.Activation);
        Assert.Equal(action == "special" ? 2 : action == "attack" ? 1 : 0, table.Rolls.Count);
        if (action == "special")
            Assert.Equal(2, table.Rolls.Select(roll => roll.Target!.Id).Distinct().Count());
        Assert.Equal(action == "interact", Assert.Single(table.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.Equal(action == "move" ? 5 : 4, Assert.Single(table.Figures, figure => figure.Id == figureId).Y);
        Assert.Equal(1, (await guard.Apply(new { type = "undo" }, token)).Round);

        Task<TableView> Resolve(TableSession player, TableView view, string optionId) => player.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq,
            requestId = Guid.NewGuid().ToString("N")
        }, token);
    }

    [Fact]
    public async Task RoundEndStoryEventOffersInsertedMovementBeforeAdvancing()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"patrol","name":"夜巡","when":{"type":"round","timing":"end","rounds":[1]}}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"patrol","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"patrol"},
              "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var created = await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = created.Groups[^1].FigureIds[0];
        await guard.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置棋子" }, token);
        var secondGroup = (await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token)).Groups[^1];
        var secondId = secondGroup.FigureIds[0];
        await guard.Apply(new { type = "figure.move", figureId = secondId, x = 1, y = 3, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        var pending = await guard.Apply(new { type = "round.statusDone" }, token);

        Assert.Equal(1, pending.Round);
        Assert.Equal("action.inserted", pending.Action.Choice!.Kind);
        var first = pending.Figures.Single(figure => figure.Id == figureId);
        var second = pending.Figures.Single(figure => figure.Id == secondId);
        Assert.Equal(first.Label, second.Label);
        Assert.Equal($"{first.Label}（第 1 组）", first.DisplayLabel);
        Assert.Equal($"{second.Label}（第 2 组）", second.DisplayLabel);
        var figures = new[] { first, second };
        var moving = Assert.Single(figures, figure => figure.Id == pending.Action.Choice.FigureId);
        Assert.Equal($"{moving.DisplayLabel}可以插入行动，要怎么做？", pending.Action.Choice.Prompt);
        var waiting = Assert.Single(figures, figure => figure.Id != moving.Id);
        var optionId = pending.Action.Choice.Options!.First(option => option.Id.StartsWith("cell:")).Id;
        var coordinates = optionId.Split(':');
        var next = await guard.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice.Id,
            optionId, seq = pending.Seq, requestId = "patrol" }, token);
        Assert.Equal($"{waiting.DisplayLabel}可以插入行动，要怎么做？", next.Action.Choice!.Prompt);
        Assert.Equal(waiting.Id, next.Action.Choice.FigureId);
        Assert.Contains(next.Log, entry => entry.Seq == pending.Seq
            && entry.Text.Contains($"移动 {moving.DisplayLabel}") && entry.Movement?.FigureId == moving.Id);
        var finished = await guard.Apply(new { type = "choice.resolve", choiceId = next.Action.Choice.Id,
            optionId = "pass", seq = next.Seq, requestId = "patrol-second" }, token);

        Assert.Equal(pending.Seq, finished.Seq);
        Assert.Equal(2, finished.Round);
        Assert.Null(finished.Action.Choice);
        var moved = finished.Figures.Single(figure => figure.Id == moving.Id);
        Assert.Equal(int.Parse(coordinates[1]), moved.X);
        Assert.Equal(int.Parse(coordinates[2]), moved.Y);
        var undone = await guard.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal("status", undone.Phase);
        var restored = undone.Figures.Single(figure => figure.Id == moving.Id);
        Assert.Equal((moving.X, moving.Y), (restored.X, restored.Y));
    }

    [Fact]
    public async Task MissionInitiativeAndPriorityUseTheSameCandidatesForProjectionAndSubmission()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1],[4,1],[5,1],[6,1]]");
        script["setup"]!["groups"] = JsonNode.Parse("""
            [
              {"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
              {"ref":"patrol","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}
            ]
            """);
        package["effects"] = JsonNode.Parse("""
            [
              {"id":"first","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                "mode":"script","timing":["mission.start"],
                "operations":[{"type":"setRoundInitiative","seat":"p1"}]},
              {"id":"priority","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                "mode":"script","timing":["round.end"],"conditions":{"type":"round","round":1},
                "operations":[{"type":"prioritizeNextActivation","groupRef":"patrol"}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var first = await hero.Connect(room, "运输队", token);
        await officer.Join(room, "守卫", "p1", token);
        Assert.Equal("p1", first.Initiative);
        Assert.Equal("p1", first.ActivationTurn);
        async Task CheckReload(TableView expected)
        {
            await using var reopened = new TactableApp(app.DataPath);
            await using var reader = new TableSession(reopened, officer.PlayerId);
            var restored = await reader.Connect(room, "守卫", token);
            Assert.Equal(expected.Initiative, restored.Initiative);
            Assert.Equal(expected.ActivationTurn, restored.ActivationTurn);
        }
        await CheckReload(first);
        var groups = first.Groups.Where(group => group.Owner == "p1").ToArray();
        Assert.Equal(2, groups.Length);

        await hero.Apply(new { type = "round.end" }, token);
        var second = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, second.Round);
        Assert.Equal("p1", second.Initiative);
        var offered = Assert.Single(second.Action.Available).TargetIds!;
        var priority = Assert.Single(offered);
        var other = Assert.Single(groups.Where(group => group.Id != priority));
        var rejected = await officer.Do(new { type = "activation.start", groupId = other.Id }, token);
        Assert.Equal("请先激活任务指定的部署组", rejected.Error);
        await officer.Apply(new { type = "activation.start", groupId = priority }, token);
        var undone = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(offered, Assert.Single(undone.Action.Available).TargetIds);
        await CheckReload(undone);
        await officer.Apply(new { type = "activation.start", groupId = priority }, token);
        var finished = await officer.Apply(new { type = "activation.end" }, token);
        await CheckReload(finished);
        await hero.Apply(new { type = "round.end" }, token);
        var third = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("p1", third.ActivationTurn);
        Assert.Equal(2, Assert.Single(third.Action.Available).TargetIds!.Length);
    }

    [Fact]
    public async Task FollowUpStoryEventChoosesTestTargetsAfterInsertedMovement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""[{"defId":"crate","x":3,"y":1,"ref":"supplies"}]""");
        var script = scenario["script"]!;
        script["setup"]!["groups"]!.AsArray().Clear();
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["figures"] = 1;
        unit["attributes"] = JsonNode.Parse("""{"alertness":["strike"]}""");
        script["events"] = JsonNode.Parse("""
            [{"id":"approach","when":{"type":"round","timing":"end","rounds":[1]}},
             {"id":"inspect","when":{"type":"event","eventId":"approach","timing":"now"},
              "actions":[{"type":"waitForInsertedActions"},
                         {"type":"figure.testTargets","selector":{"seat":"p1","unitDefId":"p1-unit-1"},
                          "targetDefIds":["crate"],"targetWithin":1,"minimumTargetCount":1,
                          "test":{"attribute":"alertness","requiredSuccesses":1}},
                         {"type":"tracker.set","id":"threat","value":4}]}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"patrol","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"approach"},
              "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var created = await guard.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var figureId = Assert.Single(created.Groups[^1].FigureIds);
        await guard.Apply(new { type = "figure.move", figureId, x = 1, y = 1, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "round.end" }, token);
        var movement = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("action.inserted", movement.Action.Choice!.Kind);
        Assert.Empty(movement.Rolls);

        var check = await Resolve(movement, "cell:2:1", "approach");
        Assert.Equal(movement.Seq, check.Seq);
        Assert.Equal(1, check.Round);
        Assert.Equal("story.figureTestTarget", check.Action.Choice!.Kind);
        Assert.Equal(["cell:3:1", "$skip"], check.Action.Choice.Options!.Select(option => option.Id));
        var done = await Resolve(check, "cell:3:1", "inspect");
        Assert.Equal(2, done.Round);
        Assert.Null(done.Action.Choice);
        Assert.Equal(figureId, Assert.Single(done.Rolls).AttackerFigureId);
        Assert.Equal(4, done.Trackers.Single(tracker => tracker.Id == "threat").Value);

        Task<TableView> Resolve(TableView view, string optionId, string requestId) => guard.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId
        }, token);
    }

    [Fact]
    public async Task MissionGroupEndInsertsAnActionOnceAfterTheLastFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        ((JsonArray)package["units"]!).Single(unit => unit!["id"]!.GetValue<string>() == "p1-unit-1")!["figures"] = 1;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        package["effects"] = JsonNode.Parse("""
            [
              {"id":"setup","schemaVersion":1,"source":{"kind":"mission","ref":"crate-run"},
                "mode":"script","timing":["mission.start"],
                "operations":[{"type":"setRegularActivation","groupRef":"guard","enabled":false}]},
              {"id":"patrol","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                "mode":"triggered","timing":["activation.groupEnd"],
                "conditions":{"type":"compare","ref":"activation.seat","operator":"eq","value":"p2"},
                "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var first = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var heroGroup = first.Groups.First(group => group.Owner == "p2");
        var guardGroup = first.Groups.Single(group => group.Owner == "p1");
        var rejected = await guard.Do(new { type = "activation.start", groupId = guardGroup.Id }, token);
        Assert.False(rejected.Ok);
        await hero.Apply(new { type = "activation.start", groupId = heroGroup.Id }, token);
        var pending = await hero.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p1", pending.Action.WaitingFor);
        Assert.Null(pending.Action.Choice!.Kind);
        var guardView = await guard.View(view => view.Seq == pending.Seq, token);
        var choice = guardView.Action.Choice!;
        Assert.Equal("action.inserted", choice.Kind);
        var option = choice.Options!.First(item => item.Id.StartsWith("cell:"));
        var resolved = await guard.Apply(new { type = "choice.resolve", choiceId = choice.Id,
            optionId = option.Id, seq = guardView.Seq, requestId = "patrol-response" }, token);
        Assert.Null(resolved.Action.Choice);
        Assert.Equal(0, resolved.Groups.Single(group => group.Id == guardGroup.Id).ActivationsUsed);
        var undone = await guard.Apply(new { type = "undo" }, token);
        Assert.Equal(heroGroup.Id, undone.Activation?.GroupId);
        Assert.Null(undone.Action.Choice);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    public async Task MoveActionChoiceUsesTheActingFigureAndReducesOnlyNewPoints(int speed, int quietBalance)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var entrance = scenario["zones"]!.AsArray().Single(zone => (string?)zone!["seat"] == "p2")!;
        var script = scenario["script"]!;
        script["regions"]![0]!["cells"] = entrance["cells"]!.DeepClone();
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["speed"] = speed;
        unit["strain"] = 3;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"noise","name":"移动时控制声响","when":{"type":"moveAction","seat":"p2"},
                "repeat":"eachMatch","choice":{"seat":"p2","options":["quiet","loud"]}},
              {"id":"quiet","name":"放慢脚步","when":{"type":"manual"},"mode":"manual","hint":{"text":"放慢脚步"},
                "repeat":"eachMatch",
                "actions":[{"type":"moveAction.reducePoints","value":2}]},
              {"id":"loud","name":"照常移动","when":{"type":"manual"},"mode":"manual","hint":{"text":"照常移动"},"repeat":"eachMatch"},
              {"id":"respond","name":"守卫听见响声","when":{"type":"all","conditions":[
                {"type":"moveAction","seat":"p2"},
                {"type":"event","eventId":"loud","timing":"now"},
                {"type":"figure","state":"inside","regionId":"depot","selector":{"seat":"p2"},"byActor":true}]},
                "repeat":"eachMatch","choice":{"seat":"p1","options":["alert"]}},
              {"id":"alert","name":"提高警戒","when":{"type":"moveAction","seat":"p2"},
                "mode":"manual","hint":{"text":"提高警戒"},"repeat":"eachMatch",
                "actions":[{"type":"tracker.adjust","id":"threat","delta":3}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var opened = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        await hero.Apply(new { type = "activation.start", groupId = opened.Groups.First(group => group.Owner == "p2").Id }, token);
        var bought = await hero.Apply(new { type = "action.strainMove" }, token);
        Assert.Null(bought.Action.Choice);
        Assert.Equal(1, bought.Action.MovementPoints);

        var pending = await hero.Apply(new { type = "action.move" }, token);
        Assert.Equal("story.event", pending.Action.Choice!.Kind);
        Assert.Equal(1 + speed, pending.Action.MovementPoints);
        var quiet = await Choose(hero, pending, "quiet");
        Assert.Equal(quietBalance, quiet.Action.MovementPoints);
        Assert.Equal(1, quiet.Action.ActionsLeft);
        Assert.Null(quiet.Action.Choice);

        var repeat = await hero.Apply(new { type = "action.move" }, token);
        var loud = await Choose(hero, repeat, "loud");
        Assert.Equal("p1", loud.Action.WaitingFor);
        var response = await guard.View(view => view.Seq == loud.Seq && view.Action.ActiveSeat == "p1", token);
        Assert.Equal("alert", Assert.Single(response.Action.Choice!.Options!).Id);
        var done = await Choose(guard, response, "alert");
        Assert.Equal(quietBalance + speed, done.Action.MovementPoints);
        Assert.Equal(0, done.Action.ActionsLeft);
        Assert.Null(done.Action.Choice);
        var beforeThreat = response.Trackers.Single(tracker => tracker.Id == "threat").Value;
        Assert.Equal(beforeThreat + 3, done.Trackers.Single(tracker => tracker.Id == "threat").Value);

        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(quietBalance, undone.Action.MovementPoints);
        Assert.Equal(1, undone.Action.ActionsLeft);
        Assert.Equal(beforeThreat, undone.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Null(undone.Action.Choice);

        Task<TableView> Choose(TableSession player, TableView view, string optionId) => player.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
            requestId = $"move-{view.Seq}-{optionId}"
        }, token);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task StoryReadsActualThreatAfterAnIncrease(bool blocked, bool expectsChoice)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["effects"] = JsonNode.Parse("""
            [{"id":"supply-delay","schemaVersion":1,"source":{"kind":"card","ref":"p2-card-01"},
              "mode":"activated","timing":["resource.beforeIncrease"],
              "conditions":{"type":"compare","ref":"resource.source","operator":"eq","value":"mission"},
              "operations":[{"type":"reduceResourceIncrease","amount":2}]}]
            """);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [{"id":"delivery","name":"补给到站","when":{"type":"round","timing":"statusStart","rounds":[1]},
              "actions":[{"type":"tracker.adjust","id":"threat","delta":2},
                         {"type":"tracker.set","id":"threat-level","value":{"trackerId":"threat","multiplier":1}}]}]
            """);
        if (blocked)
            script["events"]![0]!["actions"]!.AsArray().Insert(0,
                JsonNode.Parse("""{"type":"tracker.blockIncrease","id":"threat","active":true}"""));
        script["results"] = JsonNode.Parse("""
            [{"id":"alarm","winner":"p1","story":{"text":"警报响起"},
              "when":{"type":"tracker","id":"threat","op":"gte","value":2}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await hero.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
        await hero.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 1 }, token);
        var pending = await hero.Apply(new { type = "round.end" }, token);
        Assert.Equal(expectsChoice, pending.Action.Choice is not null);
        Assert.Null(pending.Story!.Result);
        var finished = pending;
        if (expectsChoice)
        {
            Assert.Equal(1, pending.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
            finished = await hero.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice!.Id,
                optionId = "activate", seq = pending.Seq, requestId = Guid.NewGuid() }, token);
        }
        Assert.Null(finished.Action.Choice);
        Assert.Null(finished.Story!.Result);
        Assert.Equal(0, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal(0, finished.Trackers.Single(tracker => tracker.Id == "threat-level").Value);
    }

    [Fact]
    public async Task FailedStoryActionRollsBackUserChangeAndDoesNotAdvanceSeq()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"spike","name":"警报","when":{"type":"tracker","id":"threat","op":"gte","value":1},
              "actions":[{"type":"tracker.adjust","id":"threat-level","delta":2147483647}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        await hero.Connect(roomId, "英雄", token);
        var failed = await hero.Do(new { type = "tracker.set", trackerId = "threat", value = 1 }, token);
        Assert.False(failed.Ok);
        Assert.Equal("数值超出范围", failed.Error);
        var safe = await hero.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = -1 }, token);
        Assert.Equal(1, safe.Seq);
        Assert.Equal(0, safe.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.DoesNotContain(safe.Log, entry => entry.Text.Contains("警报"));
    }

    [Fact]
    public async Task HeroesAtDifferentExitMarkersEndMissionAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![1]!["ref"] = "exit-east";
        scenario["script"]!["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"运输队抵达出口"},
              "when":{"type":"figure","selector":{"heroes":true,"match":"all"},"state":"inside",
                 "refs":["crate","exit-east"],"within":1}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var heroes = initial.Figures.Where(figure => figure.Owner == "p2").ToArray();
        var first = await hero.Apply(new { type = "figure.move", figureId = heroes[0].Id, x = 5, y = 2, reason = "抵达出口" }, token);
        Assert.Null(first.Story!.Result);

        var finished = await hero.Apply(new { type = "figure.move", figureId = heroes[1].Id, x = 7, y = 5, reason = "抵达出口" }, token);
        Assert.Equal("done", finished.Story!.Result?.Id);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Story!.Result);
        Assert.Equal(first.Figures.Select(figure => (figure.Id, figure.X, figure.Y)),
            undone.Figures.Select(figure => (figure.Id, figure.X, figure.Y)));
    }

    [Fact]
    public async Task RegionCountGatesInteractionInProjectionAndServer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["interactions"] = JsonNode.Parse("""
            [{"id":"open","target":{"kind":"door","ref":"north"},"actor":{"seat":"p2"},
              "when":{"type":"figure","selector":{"seat":"p1"},"state":"inside","regionId":"depot","op":"lte","value":2}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        await guard.Join(roomId, "守卫", "p1", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        var sentry = initial.Figures.First(figure => figure.Owner == "p1");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 4, reason = "布置运输队" }, token);
        await guard.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队先行动" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var door = new { kind = "door", id = "north" };
        var interact = new { type = "interact", figureId = actor.Id, target = door };
        Assert.DoesNotContain(active.Action.Available.Where(option => option.Type == "interact")
            .SelectMany(option => option.TargetIds ?? []), id => id == door.id);
        Assert.Equal("当前棋子不符合互动条件", (await hero.Do(interact, token)).Error);

        var moved = await guard.Apply(new { type = "figure.move", figureId = sentry.Id, x = 4, y = 1, reason = "调动守卫" }, token);
        var enabled = await hero.View(view => view.Seq == moved.Seq, token);
        Assert.Contains(door.id, Assert.Single(enabled.Action.Available, option => option.Type == "interact").TargetIds!);
        var opened = await hero.Apply(interact, token);
        Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == "v:6,4").Open);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task ComparingAdjacentFigureCountsGatesInteractionInProjectionAndServer(int tokens, bool canOpen)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"defId":"crate","ref":"north-signal","x":4,"y":3},
             {"defId":"crate","ref":"south-signal","x":4,"y":5}]
            """);
        var script = scenario["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[3,3],[4,5]]");
        script["setup"]!["groups"]![0]!["reserve"] = false;
        script["setup"]!["groups"]![0]!["regionId"] = "depot";
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["interactions"] = JsonNode.Parse("""
            [{"id":"open","target":{"kind":"door","ref":"north"},"actor":{"seat":"p2"},
              "when":{"type":"compareFigureCounts","op":"gt",
                "left":{"where":{"type":"figure","selector":{"seat":"p2"},"state":"adjacent",
                  "refs":["north-signal","south-signal"]},"weightBy":"heroActivationTokens"},
                "right":{"where":{"type":"figure","selector":{"seat":"p1"},"state":"adjacent",
                  "refs":["north-signal","south-signal"]}}}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 4, reason = "布置运输队" }, token);
        await hero.Apply(new { type = "group.setActivationTokens", groupId = actor.GroupId, tokens }, token);
        await guard.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队先行动" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var door = new { kind = "door", id = "north" };
        var interact = new { type = "interact", figureId = actor.Id, target = door };

        // 运输队员靠近两枚标记，只计一次。守卫中一枚相邻，另一枚站在标记上。
        Assert.Equal(canOpen, active.Action.Available.Where(option => option.Type == "interact")
            .SelectMany(option => option.TargetIds ?? []).Contains(door.id));
        if (canOpen)
        {
            var opened = await hero.Apply(interact, token);
            Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == "v:6,4").Open);
        }
        else
        {
            Assert.Equal("当前棋子不符合互动条件", (await hero.Do(interact, token)).Error);
        }
    }

    [Fact]
    public async Task TokenInsideRegionGatesInteractionInProjectionAndServer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"]![0]!["faceUp"] = true;
        var script = scenario["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[3,3]]");
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["interactions"] = JsonNode.Parse("""
            [{"id":"open","target":{"kind":"door","ref":"north"},"actor":{"seat":"p2"},
              "when":{"type":"token","refs":["crate"],"state":"inside","regionId":"depot"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var crate = Assert.Single(initial.Tokens, item => item.X == 5 && item.Y == 2);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = actor.Id, x = 5, y = 4, reason = "布置运输队" }, token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队先行动" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var door = new { kind = "door", id = "north" };
        var interact = new { type = "interact", figureId = actor.Id, target = door };
        Assert.DoesNotContain(active.Action.Available.Where(option => option.Type == "interact")
            .SelectMany(option => option.TargetIds ?? []), id => id == door.id);
        Assert.Equal("当前棋子不符合互动条件", (await hero.Do(interact, token)).Error);

        var enabled = await hero.Apply(new { type = "token.move", tokenId = crate.Id, x = 3, y = 3 }, token);
        Assert.Contains(door.id, Assert.Single(enabled.Action.Available, option => option.Type == "interact").TargetIds!);
        var opened = await hero.Apply(interact, token);
        Assert.True(Assert.Single(opened.Map.Edges, edge => edge.Id == "v:6,4").Open);
    }

    [Fact]
    public async Task FigureSightCountUsesCurrentDoorAndCountsEachFigureOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"defId":"beacon","ref":"near","x":6,"y":4},
             {"defId":"beacon","ref":"far","x":7,"y":4}]
            """);
        var deployment = scenario["zones"]!.AsArray().Single(zone => (string?)zone!["seat"] == "p2")!;
        deployment["cells"] = JsonNode.Parse("[[5,4]]");
        var script = scenario["script"]!;
        script["doors"] = JsonNode.Parse("""[{"id":"north","edgeIds":["v:6,4"]}]""");
        script["events"] = JsonNode.Parse("""
            [{"id":"near-sight","name":"近处信号灯发现运输队","story":{"text":"近处信号灯发现运输队"},
              "when":{"type":"figure","selector":{"seat":"p2"},"state":"lineOfSight","refs":["near"]}},
             {"id":"far-sight","name":"远处信号灯发现运输队","story":{"text":"远处信号灯发现运输队"},
              "when":{"type":"figure","selector":{"seat":"p2"},"state":"lineOfSight","refs":["far"]}},
             {"id":"sight-count","name":"清点运输队","story":{"text":"清点运输队"},
              "when":{"type":"figure","selector":{"seat":"p2"},"state":"lineOfSight","refs":["near","far"],"op":"eq","value":1}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        var actor = initial.Figures.First(figure => figure.Owner == "p2");
        Assert.Equal((5, 4), (actor.X, actor.Y));
        Assert.Empty(initial.Story!.Events);

        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队先行动" }, token);
        await hero.Apply(new { type = "activation.start", groupId = actor.GroupId }, token);
        var target = new { kind = "door", id = "north" };
        var opened = await hero.Apply(new { type = "interact", figureId = actor.Id, target }, token);
        Assert.Equal(new[] { "far-sight", "near-sight", "sight-count" },
            opened.Story!.Events.Select(item => item.Id).Order());
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(7, true)]
    [InlineData(7, false, 3)]
    [InlineData(7, true, 3)]
    [InlineData(4, false, -1)]
    public async Task CampaignRoundHealthExpiryResolvesDefeatBeforeAdvancing(int damage, bool rescue, int levelDelta = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p1-unit-1")!;
        unit["health"] = 5;
        unit["figures"] = 1;
        var script = package["scenarios"]![0]!["script"]!;
        var group = script["setup"]!["groups"]![0]!;
        group["reserve"] = false;
        group["regionId"] = "depot";
        script["events"] = JsonNode.Parse("""
            [{"id":"lost","name":"失守","story":{"text":"守卫倒下"},
              "when":{"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"}}]
            """);
        var effects = JsonNode.Parse("""
            [{"id":"boost","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["round.end"],"operations":[
                {"type":"modifyStat","target":{"kind":"self"},"stat":"health","delta":3,"duration":{"type":"round"}},
                {"type":"damage","target":{"kind":"self"},"amount":1}]}]
            """)!.AsArray();
        var operations = effects[0]!["operations"]!.AsArray();
        operations[1]!["amount"] = damage;
        if (levelDelta != 0)
        {
            package["storybooks"]![0]!["flow"]!["steps"]![0]!["threatLevel"] = 5;
            group["stats"] = JsonNode.Parse("""{"health":{"trackerId":"threat-level","multiplier":1}}""");
            if (levelDelta > 0)
                operations.RemoveAt(0);
            operations.Insert(0, JsonNode.Parse("""
                {"type":"modifyThreatLevel","delta":1,"duration":{"type":"round"}}
                """));
            operations[0]!["delta"] = levelDelta;
        }
        if (rescue)
            effects.Add(JsonNode.Parse("""
                {"id":"rescue","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                 "mode":"replacement","timing":["figure.beforeDefeat"],"operations":[
                   {"type":"choose","choiceId":"save","source":[{"id":"yes","label":"恢复"}],"required":false,"prompt":"是否恢复"},
                   {"type":"if","condition":{"type":"compare","ref":"choice.save","operator":"eq","value":"yes"},
                    "then":[{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":3}]}]}]}
                """));
        package["effects"] = effects;
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var opening = await hero.Connect(room, "英雄", token);
        await guard.Join(room, "指挥官", "p1", token);
        var id = Assert.Single(opening.Figures, figure => figure.Owner == "p1" && figure.X is not null).Id;
        await hero.Apply(new { type = "round.end" }, token);
        var view = await guard.Apply(new { type = "round.statusDone" }, token);
        if (rescue)
        {
            Assert.Equal(1, view.Round);
            view = await guard.Apply(new { type = "choice.resolve", choiceId = view.Action.Choice!.Id,
                optionId = "yes", seq = view.Seq, requestId = "recover" }, token);
        }
        Assert.Equal(2, view.Round);
        var figure = view.Figures.Single(item => item.Id == id);
        var defeated = damage >= 5 && !rescue;
        Assert.Equal(defeated, figure.Defeated);
        if (!defeated)
            Assert.Equal(4, figure.Damage);
        Assert.Equal(defeated ? 1 : 0, view.Story!.Events.Count(item => item.Id == "lost"));
    }

    [Fact]
    public async Task RoundEndTrackerAdjustmentCountsMatchingFiguresByHeroActivationTokens()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var deployment = scenario["zones"]!.AsArray().Single(zone => (string?)zone!["seat"] == "p2")!;
        deployment["cells"] = JsonNode.Parse("[[4,4],[5,4]]");
        var script = scenario["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[4,4],[5,4]]");
        script["events"] = JsonNode.Parse("""
            [{"id":"inventory","name":"轮末清点","repeat":"perRound","when":{"type":"round","timing":"end"},
              "actions":[{"type":"tracker.adjust","id":"threat","figureCount":{
                "where":{"type":"figure","selector":{"seat":"p2"},"state":"inside","regionId":"depot"},
                "weightBy":"heroActivationTokens"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var figures = initial.Figures.Where(figure => figure.Owner == "p2").ToArray();
        Assert.Equal(2, figures.Length);
        await hero.Apply(new { type = "group.setActivationTokens", groupId = figures[0].GroupId, tokens = 2 }, token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        var advanced = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(3, advanced.Trackers.Single(tracker => tracker.Id == "threat").Value
            - status.Trackers.Single(tracker => tracker.Id == "threat").Value);

        await hero.Apply(new { type = "figure.move", figureId = figures[0].Id, x = 4, y = 5, reason = "离开仓库" }, token);
        status = await hero.Apply(new { type = "round.end" }, token);
        advanced = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(1, advanced.Trackers.Single(tracker => tracker.Id == "threat").Value
            - status.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Fact]
    public async Task RoundEndTrackerCountsDeployedFiguresAtTheirIndividualCost()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var units = package["units"]!.AsArray();
        units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["reinforceCost"] = 2;
        units.Single(unit => (string?)unit!["id"] == "p1-unit-3")!["cost"] = 7;
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"squad","unitDefId":"p1-unit-1","seat":"p1","cells":[[1,1],[2,1],[3,1]]},
             {"ref":"guard","unitDefId":"p1-unit-3","seat":"p1","cells":[[1,2]]},
             {"ref":"reserve","unitDefId":"p1-unit-4","seat":"p1","reserve":true}]
            """);
        script["events"] = JsonNode.Parse("""
            [{"id":"inventory","name":"轮末清点","repeat":"perRound","when":{"type":"round","timing":"end"},
              "actions":[{"type":"tracker.adjust","id":"threat","figureCount":{
                "where":{"type":"figure","selector":{"seat":"p1"},"state":"deployed"},
                "weightBy":"figureCost"}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var member = initial.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await guard.Apply(new { type = "figure.defeat", figureId = member.Id }, token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        var advanced = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(7 + 2 * 2, advanced.Trackers.Single(tracker => tracker.Id == "threat").Value
            - status.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Fact]
    public async Task TrackerAdjustmentCountsEnabledMatchingCardsInTheSelectedZone()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var json = await StoryDataTests.StoryPackage(http);
        json["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"boon-p2","name":"增益","deck":"奖励","cost":0,"side":"p2"}
            """));
        json["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"boon-p1","name":"减益","deck":"奖励","cost":0,"side":"p1"}
            """));
        json["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"count","name":"清点","when":{"type":"manual"},"mode":"manual",
              "hint":{"text":"清点并更新计数器。"},
              "actions":[{"type":"tracker.adjust","id":"threat","cardCount":
                {"zoneId":"p2-play","decks":["奖励"],"side":"p2","multiplier":2}}]}]
            """);
        using var imported = await StoryDataTests.Import(http, json);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync());

        var package = json.Deserialize<PackageDef>(Database.Json)!;
        var scene = package.Scenarios[0];
        var map = package.Maps.Single(item => item.Id == scene.MapId);
        var board = new BoardState(map, 1, "p2")
        {
            Story = new("depot", "crate-run", 1),
            Trackers = [new("threat", "威胁", null, 0)],
            Zones = RoomState.CreateZones()
        };
        var heroPlay = board.Zones.Single(zone => zone.Id == "p2-play");
        heroPlay.Cards.Add(new("valid-1", "boon-p2", true, false));
        heroPlay.Cards.Add(new("valid-2", "boon-p2", true, false));
        heroPlay.Cards.Add(new("disabled", "boon-p2", true, false) { Disabled = true });
        heroPlay.Cards.Add(new("unknown", "not-in-package", true, false));
        board.Zones.Single(zone => zone.Id == "p2-deck").Cards.Add(new("deck", "boon-p2", true, false));
        board.Zones.Single(zone => zone.Id == "p2-discard").Cards.Add(new("discard", "boon-p2", true, false));
        board.Zones.Single(zone => zone.Id == "p1-play").Cards.Add(new("wrong-zone", "boon-p2", true, false));
        board.Zones.Single(zone => zone.Id == "p2-play").Cards.Add(new("wrong-side", "boon-p1", true, false));

        var room = new RoomState("room", "code", "补给点", "campaign", package, scene.Id,
            DateTimeOffset.UtcNow, [], board);
        new StoryEngine(room, board, 1).Trigger("count", default);

        Assert.Equal(4, board.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Fact]
    public async Task ScenarioEffectCanSignalTaskEndAfterResolvingItsChoice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var script = package["scenarios"]![0]!["script"]!;
        script["events"] = JsonNode.Parse("""
            [
              {"id":"sweep","name":"场地清扫","when":{"type":"round","timing":"end"}},
              {"id":"actor","name":"发起者","when":{"type":"all","conditions":[
                {"type":"storySignal","id":"sweeping"},
                {"type":"figure","state":"inside","regionId":"depot","selector":{"seat":"p2"},"byActor":true}]}},
              {"id":"missing","name":"引用失效","when":{"type":"storySignal","id":"invalid"}}
            ]
            """);
        script["results"]![0]!["mode"] = "auto";
        script["results"]![0]!["when"] = JsonNode.Parse("""{"type":"storySignal","id":"swept"}""");
        package["effects"] = JsonNode.Parse("""
            [{"id":"sweep","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"script","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"sweep"},
              "operations":[
                {"type":"emitStorySignal","id":"invalid","figure":"attack.attacker"},
                {"type":"choose","choiceId":"sweep","required":true,"prompt":"选择清扫方式","source":["slow","fast"]},
                {"type":"resource","target":"p1","resourceId":"threat","delta":1},
                {"type":"emitStorySignal","id":"sweeping"},
                {"type":"emitStorySignal","id":"swept"}
              ]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var status = await hero.Apply(new { type = "round.end" }, token);
        var pending = await guard.Apply(new { type = "round.statusDone" }, token);
        Assert.Null(pending.Story?.Result);
        var threat = status.Trackers.Single(tracker => tracker.Id == "threat").Value;
        Assert.Equal(threat, pending.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Equal("选择清扫方式", pending.Action.Choice!.Prompt);

        var finished = await guard.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice.Id,
            optionId = "slow", seq = pending.Seq, requestId = "sweep" }, token);
        Assert.Equal(1, finished.Round);
        Assert.Equal("done", finished.Story?.Result?.Id);
        Assert.Equal(threat + 1, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.DoesNotContain(finished.Log, entry => entry.Text.Contains("引用失效"));
        Assert.DoesNotContain(finished.Log, entry => entry.Text.Contains("发起者"));
    }

    [Theory]
    [InlineData("quiet", 3, 0)]
    [InlineData("loud", 4, 2)]
    public async Task AttackCanTradeDamageForAvoidingAStorySignal(string option, int expectedDamage, int expectedSignals)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        var script = scenario["script"]!;
        script["regions"] = JsonNode.Parse("""
            [{"id":"depot","name":"仓库","cells":[[1,1]]},
             {"id":"hallway","name":"过道","cells":[[2,1]]}]
            """);
        script["setup"]!["groups"] = JsonNode.Parse("""
            [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
            """);
        script["events"] = JsonNode.Parse("""
            [
              {"id":"hear","name":"守卫听见声响","when":{"type":"all","conditions":[
                  {"type":"storySignal","id":"noise"},
                  {"type":"figure","state":"inside","regionId":"hallway","selector":{"seat":"p2"},"byActor":true}]},
                "repeat":"eachMatch","choice":{"seat":"p1","options":["alert"]}},
              {"id":"alert","name":"提高警戒","when":{"type":"all","conditions":[
                  {"type":"storySignal","id":"noise"},
                  {"type":"figure","state":"inside","regionId":"hallway","selector":{"seat":"p2"},"byActor":true}]},
                "mode":"manual","hint":{"text":"提高警戒"},"repeat":"eachMatch",
                "actions":[{"type":"tracker.adjust","id":"threat","delta":3}]}
            ]
            """);
        foreach (var unit in package["units"]!.AsArray().Where(item => (string?)item!["id"] is "p1-unit-1" or "p2-unit-3"))
        {
            unit!["figures"] = 1;
            unit["health"] = 20;
            unit["surges"] = new JsonArray();
        }
        foreach (var die in package["dice"]!.AsArray().Where(item => (string?)item!["id"] is "strike" or "guard"))
            foreach (var face in die!["faces"]!.AsArray())
            {
                face!["damage"] = (string?)die["id"] == "strike" ? 2 : 0;
                face["surge"] = 0;
                face["block"] = 0;
                face["dodge"] = 0;
            }
        package["effects"] = JsonNode.Parse("""
            [
              {"id":"attack-noise","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                "mode":"triggered","timing":["attack.declare"],
                "conditions":{"type":"compare","ref":"attack.seat","operator":"eq","value":"p2"},
                "operations":[
                  {"type":"choose","choiceId":"noise","required":true,"prompt":"选择攻击方式","source":["quiet","loud"]},
                  {"type":"if","condition":{"type":"compare","ref":"choice.noise","operator":"eq","value":"quiet"},
                    "then":[{"type":"modifyRoll","roll":"current","field":"damage","delta":-1},
                      {"type":"recordAttackFlag","key":"quiet"}]}]},
              {"id":"attack-finished","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
                "mode":"triggered","timing":["attack.after"],
                "conditions":{"type":"all","all":[
                  {"type":"compare","ref":"attack.seat","operator":"eq","value":"p2"},
                  {"type":"not","not":{"type":"compare","ref":"attack.flag.quiet","operator":"eq","value":true}}]},
                "operations":[{"type":"emitStorySignal","id":"noise","figure":"attack.attacker"},
                  {"type":"emitStorySignal","id":"noise","figure":"attack.attacker"}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var room = await Start(http, hero.PlayerId, token);
        var opened = await hero.Connect(room, "运输队", token);
        await guard.Join(room, "守卫", "p1", token);
        var attacker = opened.Figures.Last(figure => figure.Owner == "p2");
        var defender = Assert.Single(opened.Figures, figure => figure.Owner == "p1");
        await hero.Apply(new { type = "figure.move", figureId = attacker.Id, x = 2, y = 1, reason = "布置棋子" }, token);
        var active = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var offered = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = defender.Id }
        }, token);
        Assert.Equal(["quiet", "loud"], offered.Action.Choice!.Options!.Select(item => item.Id));
        Assert.Empty(offered.Rolls);
        var done = await Choose(hero, offered, option);
        if (expectedSignals > 0)
        {
            Assert.Equal("p1", done.Action.WaitingFor);
            done = await guard.View(view => view.Seq == done.Seq && view.Action.Choice?.Options is not null, token);
        }
        for (var resolved = 0; resolved < expectedSignals; resolved++)
        {
            Assert.Equal("story.event", done.Action.Choice!.Kind);
            Assert.Equal("alert", Assert.Single(done.Action.Choice.Options!).Id);
            Assert.Equal(expectedDamage, done.Figures.Single(figure => figure.Id == defender.Id).Damage);
            Assert.Equal(Threat(active) + 3 * resolved, Threat(done));
            var resolvedChoiceId = done.Action.Choice.Id;
            done = await Choose(guard, done, "alert");
            Assert.NotEqual(resolvedChoiceId, done.Action.Choice?.Id);
        }

        Assert.Null(done.Action.Choice);
        Assert.Equal(expectedDamage, done.Figures.Single(figure => figure.Id == defender.Id).Damage);
        Assert.Equal(Threat(active) + 3 * expectedSignals, Threat(done));
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == defender.Id).Damage);
        Assert.Equal(Threat(active), Threat(undone));
        Assert.Equal(active.Action.ActionsLeft, undone.Action.ActionsLeft);

        static int Threat(TableView view) => view.Trackers.Single(tracker => tracker.Id == "threat").Value;
        Task<TableView> Choose(TableSession player, TableView view, string optionId) => player.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId = Guid.NewGuid()
        }, token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EvacuatedHeroesStayOffMapAndCountAfterRestart(bool legacySnapshot)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        string roomId;
        string firstHeroId;
        string secondHeroId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var script = package["scenarios"]![0]!["script"]!;
            script["events"] = JsonNode.Parse("""
                [{"id":"exit","name":"撤离","repeat":"eachMatch",
                  "when":{"type":"figure","selector":{"heroes":true},"state":"entered","regionId":"depot"},
                  "actions":[{"type":"figure.evacuate","selector":{"heroes":true},"regionId":"depot"}]}]
                """);
            script["results"] = JsonNode.Parse("""
                [{"id":"done","winner":"p2","story":{"text":"运输队已经撤离"},
                  "when":{"type":"figure","selector":{"heroes":true,"match":"all"},"state":"evacuated"}}]
                """);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

            await using var hero = new TableSession(app, heroId);
            roomId = await Start(http, heroId, token);
            var initial = await hero.Connect(roomId, "运输队", token);
            var heroes = initial.Figures.Where(figure => figure.Owner == "p2").ToArray();
            firstHeroId = heroes[0].Id;
            secondHeroId = heroes[1].Id;
            var first = await hero.Apply(new { type = "figure.move", figureId = firstHeroId, x = 1, y = 1, reason = "抵达出口" }, token);
            var evacuated = first.Figures.Single(figure => figure.Id == firstHeroId);
            Assert.Null(evacuated.X);
            Assert.Null(evacuated.Y);
            Assert.True(evacuated.Evacuated);
            Assert.Equal(first.Round, evacuated.EvacuatedRound);
            Assert.Contains(first.Log, entry => entry.Seq == first.Seq && entry.Text.Contains($"撤离 {initial.Groups.Single(g => g.Id == evacuated.GroupId).Label}"));
            Assert.Null(first.Story!.Result);
        }

        if (legacySnapshot)
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(storage.DataPath, "tactable.db")
            }.ToString());
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE rooms SET snapshot = json_remove(snapshot, (
                    SELECT '$.board.figures[' || figure.key || '].evacuatedRound'
                    FROM json_each(snapshot, '$.board.figures') AS figure
                    WHERE json_extract(figure.value, '$.id') = $figure
                )) WHERE id = $room
                """;
            command.Parameters.AddWithValue("$figure", firstHeroId);
            command.Parameters.AddWithValue("$room", roomId);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, heroId);
        var reconnected = await restored.Connect(roomId, "运输队", token);
        var retired = reconnected.Figures.Single(figure => figure.Id == firstHeroId);
        Assert.Null(retired.X);
        Assert.False(retired.Defeated);
        Assert.True(retired.Evacuated);
        Assert.Equal(legacySnapshot ? (int?)null : reconnected.Round, retired.EvacuatedRound);
        Assert.Equal("棋子已撤离任务", (await restored.Do(new
            { type = "figure.move", figureId = firstHeroId, x = 2, y = 2, reason = "校验撤离" }, token)).Error);

        var finished = await restored.Apply(new { type = "figure.move", figureId = secondHeroId, x = 1, y = 1, reason = "抵达出口" }, token);
        Assert.Equal("done", finished.Story!.Result?.Id);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Story!.Result);
        Assert.True(finished.Figures.Single(figure => figure.Id == secondHeroId).Evacuated);
        Assert.True(undone.Figures.Single(figure => figure.Id == firstHeroId).Evacuated);
        var backOnMap = undone.Figures.Single(figure => figure.Id == secondHeroId);
        Assert.Equal(reconnected.Figures.Single(figure => figure.Id == secondHeroId).X, backOnMap.X);
        Assert.False(backOnMap.Evacuated);
        Assert.Null(backOnMap.EvacuatedRound);
    }

    [Fact]
    public async Task EvacuationCostRequiresMovementFromTheFigureThatActuallyLeaves()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [{"id":"exit","name":"撤离","when":{"type":"figure","selector":{"heroes":true},"state":"entered","regionId":"depot"},
              "actions":[{"type":"figure.evacuate","selector":{"heroes":true},"regionId":"depot","movementCost":1}]}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        var roomId = await StoryEngineTests.Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        await officer.Join(roomId, "守卫", "p1", token);
        var figure = initial.Figures.First(item => item.Owner == "p2");
        await hero.Apply(new { type = "figure.move", figureId = figure.Id, x = 1, y = 2, reason = "布置运输队" }, token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p2", reason = "运输队开始行动" }, token);
        await hero.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);

        var rejected = await hero.Do(new
            { type = "figure.move", figureId = figure.Id, x = 1, y = 1, reason = "测试撤离" }, token);
        Assert.Equal("移动点不足，不能撤离", rejected.Error);
        var unchanged = await hero.Apply(new
            { type = "figure.move", figureId = figure.Id, x = 2, y = 2, reason = "确认撤离未生效" }, token);
        Assert.False(unchanged.Figures.Single(item => item.Id == figure.Id).Evacuated);
    }

    [Fact]
    public async Task EvacuationChargesEachDepartingFigureWithoutUsingAnotherFiguresMovement()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var json = await StoryDataTests.StoryPackage(http);
        var script = json["scenarios"]![0]!["script"]!;
        script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1]]");
        script["events"]![0]!["actions"] = JsonNode.Parse("""
            [{"type":"figure.evacuate","selector":{"seat":"p2"},"regionId":"depot","movementCost":1}]
            """);
        var package = json.Deserialize<PackageDef>(Database.Json)!;
        var scene = package.Scenarios[0];
        var map = package.Maps.Single(map => map.Id == scene.MapId);
        var unit = package.Units.First(unit => unit.Side == "p2");
        var first = new FigureView("first", "team", "p2", unit.Id, "队员甲", 1, 1, 1, 1, 0, 0, [], [], false);
        var second = first with { Id = "second", X = 2 };
        var active = first with { Id = "active", X = 3 };
        var board = new BoardState(map, 1, "p2")
        {
            Story = new("depot", "crate-run", 1),
            Figures = [first, second, active],
            Activation = new("team", "p2", active.Id, 2, []),
            ActionState = new() { MovementPoints = 4 }
        };
        var room = new RoomState("room", "code", "货运站", "campaign", package, scene.Id, DateTimeOffset.UtcNow, [], board);
        board.StoredMovementPoints[first.Id] = 2;
        Assert.Throws<OperationError>(() => new StoryEngine(room, board, 1).Trigger("check", default));
        Assert.Equal(2, board.StoredMovementPoints[first.Id]);
        Assert.Empty(board.Story!.EvacuatedFigures);

        // 真实操作失败后会丢弃这一批次的快照。
        board.Story.Events.Clear();
        board.Story.LastTriggered.Clear();
        board.StoredMovementPoints[second.Id] = 1;
        new StoryEngine(room, board, 2).Trigger("check", default);
        Assert.Equal(4, board.ActionState.MovementPoints);
        Assert.Equal(1, board.StoredMovementPoints[first.Id]);
        Assert.False(board.StoredMovementPoints.ContainsKey(second.Id));
        Assert.Equal(new[] { first.Id, second.Id }, board.Story.EvacuatedFigures.Order());
        Assert.All(board.Figures.Take(2), figure => Assert.Equal(1, figure.EvacuatedRound));
    }

    [Fact]
    public async Task DefeatingEveryDeployedGuardDoesNotWaitForAnUnusedReserve()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        package["scenarios"]![0]!["script"]!["results"] = JsonNode.Parse("""
            [{"id":"done","winner":"p2","story":{"text":"守卫全部败退"},
              "when":{"type":"figure","selector":{"seat":"p1","wasDeployed":true,"match":"all"},"state":"defeated"}}]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        await using var hero = new TableSession(app);
        await using var guard = new TableSession(app);
        var roomId = await Start(http, hero.PlayerId, token);
        var initial = await hero.Connect(roomId, "运输队", token);
        Assert.Null(initial.Story!.Result);
        await guard.Join(roomId, "守卫", "p1", token);
        var created = await guard.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-1" }, token);
        var deployed = created.Figures.First(figure => figure.Owner == "p1");
        await guard.Apply(new { type = "figure.move", figureId = deployed.Id, x = 1, y = 1, reason = "布置守卫" }, token);

        var finished = await guard.Apply(new { type = "figure.defeat", figureId = deployed.Id }, token);
        Assert.Contains(finished.Figures, figure => figure.Owner == "p1" && !figure.Defeated && figure.X is null);
        Assert.Equal("done", finished.Story!.Result?.Id);
    }

    internal static async Task<string> Start(HttpClient http, string hero, CancellationToken token, int heroCount = 2, object? heroes = null)
    {
        http.DefaultRequestHeaders.Add("X-Player-Id", hero);
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var response = await http.PostAsJsonAsync("/api/campaigns",
            new { name = "补给点行动", packageId = "story-test", storybookId = "depot", seat = "p2", heroes = heroes ?? StoryDataTests.Heroes(heroCount), sides = new { p1 = side, p2 = side } }, token);
        response.EnsureSuccessStatusCode();
        var campaign = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
        using var created = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "补给任务", mode = "campaign", campaignId = (string)campaign["id"]!, missionId = "crate-run"
        }, token);
        created.EnsureSuccessStatusCode();
        return (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
    }
}

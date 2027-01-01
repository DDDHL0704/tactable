using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StorySampleTests
{
    [Theory]
    [InlineData("supply-route", "recover")]
    [InlineData("watch-route", "watch")]
    public async Task WalkDemoImportsAndReachesFirstSettlement(string storybookId, string missionId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var file = Path.GetFullPath("../../../../../samples/walk-demo/package.json", AppContext.BaseDirectory);
        var package = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!.AsObject();
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "仓库演练", packageId = "walk-demo", storybookId, seat = "p1",
            sides = new { p1 = side, p2 = side },
            heroes = new[]
            {
                new { id = "scout", unitDefId = "scout", name = "侦察员" },
                new { id = "porter", unitDefId = "porter", name = "搬运员" }
            }
        }, token);
        created.EnsureSuccessStatusCode();
        var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        using var setup = await http.PostAsJsonAsync($"/api/campaigns/{id}/preparation/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        using var opened = await http.PostAsJsonAsync("/api/rooms",
            new { name = "仓库演练", mode = "campaign", campaignId = id, missionId, version = 1 }, token);
        opened.EnsureSuccessStatusCode();
        var room = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        var opening = await officer.Connect(room, "守卫", token);
        if (missionId == "watch")
        {
            var attach = opening.Action.Choice!;
            Assert.Contains(attach.Options!, option => option.Id == "vest");
            opening = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = attach.Id, optionId = "vest",
                seq = opening.Seq, requestId = Guid.NewGuid()
            }, token);
            var menu = opening.Action.Choice!;
            Assert.Contains(menu.OpenGroups!.Candidates, c => c.UnitDefId == "infantry" && c.Remaining >= 2);
            opening = await officer.Apply(new
            {
                type = "choice.resolve", choiceId = menu.Id, optionId = "confirm",
                unitDefIds = new[] { "infantry", "heavy" }, seq = opening.Seq, requestId = Guid.NewGuid()
            }, token);
            while (opening.Action.Choice is { Options.Length: > 0 } pick)
                opening = await officer.Apply(new
                {
                    type = "choice.resolve", choiceId = pick.Id, optionId = pick.Options[0].Id,
                    seq = opening.Seq, requestId = Guid.NewGuid()
                }, token);
        }
        var view = await hero.Join(room, "运输队", "p2", token);
        while (view.Action.Choice is { } choice)
            view = await hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = choice.Options![0].Id,
                seq = view.Seq, requestId = Guid.NewGuid().ToString()
            }, token);

        var scout = view.Figures.Single(figure => figure.UnitDefId == "scout");
        var beacon = view.Tokens.Single(item => item.DefId == "beacon");
        await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        var result = await hero.Apply(new
        {
            type = "token.interact", figureId = scout.Id, tokenId = beacon.Id
        }, token);
        Assert.NotNull(result.Story?.Result?.RewardPreview);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SampleRunsFromBriefingToCampaignWinner(bool recover)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var hero = new TableSession(app);
        await using var officer = new TableSession(app);
        using var officerHttp = app.CreateClient();
        http.DefaultRequestHeaders.Add("X-Player-Id", hero.PlayerId);
        officerHttp.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var catalog = (await http.GetFromJsonAsync<JsonObject>("/api/packages/story-demo", token))!;
        Assert.Equal("补给路线", (string?)catalog["storybooks"]?[0]?["nameZh"]);
        Assert.Null(catalog["storybooks"]?[0]?["flow"]);
        Assert.Equal(2, catalog["maps"]!.AsArray().Count);

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给路线", packageId = "story-demo", storybookId = "supply-route", seat = "p2",
            sides = new { p1 = side, p2 = side },
            heroes = new[]
            {
                new { id = "scout", unitDefId = "scout", name = "侦察员" },
                new { id = "porter", unitDefId = "porter", name = "搬运员" }
            }
        }, token);
        created.EnsureSuccessStatusCode();
        var campaign = (await created.Content.ReadFromJsonAsync<JsonObject>(token))!;
        var campaignId = (string)campaign["id"]!;
        var path = $"/api/campaigns/{campaignId}";
        async Task<string> Open(string missionId)
        {
            using var opened = await http.PostAsJsonAsync("/api/rooms",
                new { name = "补给路线", mode = "campaign", campaignId, missionId }, token);
            opened.EnsureSuccessStatusCode();
            return (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        }
        async Task Confirm(TableView view)
        {
            var result = view.Story!.Result!;
            var settled = await hero.Apply(new { type = "campaign.settle", sides = result.RewardPreview!.Sides }, token);
            Assert.Equal("settled", settled.CampaignTaskStatus);
        }

        var roomId = await Open("recover");
        var joined = await hero.Connect(roomId, "运输队", token);
        await officer.Join(roomId, "守卫", "p1", token);
        Assert.Equal("到补给站找回遗失的补给箱。", joined.Story?.Briefing.TextZh);
        Assert.Equal("暗面标记", Assert.Single(joined.Tokens).Label);
        Assert.Equal(3, joined.Groups.Count);
        static FigureView Scout(TableView view)
        {
            var group = view.Groups.Single(group => group.UnitDefId == "scout");
            return view.Figures.Single(figure => figure.Id == group.FigureIds[0]);
        }
        var scout = Scout(joined);
        Assert.Equal("侦察员 1", scout.Label);
        Assert.Equal((0, 2), (scout.X, scout.Y));
        var porter = joined.Figures.Single(figure => figure.UnitDefId == "porter");
        Assert.Equal((0, 3), (porter.X, porter.Y));
        Assert.DoesNotContain(joined.Groups, group => group.UnitDefId == "heavy");

        if (recover)
        {
            var opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            Assert.Contains(opened.Log, entry => entry.Seq == opened.Seq && entry.Text.Contains("打开北门"));
            Assert.All(opened.Map.Edges.Where(edge => edge.Kind == "door"), edge => Assert.True(edge.Open));
            Assert.DoesNotContain(opened.Story!.Events, item => item.Id == "silent-alarm");
            Assert.Equal(2, opened.Trackers.Single(tracker => tracker.Id == "signal").Value);
            Assert.Contains(opened.Groups, group => group.UnitDefId == "infantry" && group.Activated);
            Assert.Contains(opened.Figures, figure => figure.UnitDefId == "infantry" && figure.Conditions.Contains("slowed"));
            Assert.Contains(opened.Groups, group => group.UnitDefId == "heavy");
            Assert.Contains(opened.Story.Objectives, item => item.Id == "relay");

            var undone = await hero.Apply(new { type = "undo" }, token);
            Assert.Equal(joined.Tokens, undone.Tokens);
            Assert.Equal(joined.Groups.Count, undone.Groups.Count);
            Assert.Empty(undone.Story!.Events);
            await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 1, reason = "复现剧本站位" }, token);
            var blocked = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            var officerBlocked = await officer.View(view => view.Seq == blocked.Seq, token);
            var waiting = Assert.Single(officerBlocked.Figures, figure => figure.UnitDefId == "heavy");
            Assert.DoesNotContain(blocked.Groups, group => group.UnitDefId == "heavy");
            Assert.DoesNotContain(blocked.Figures, figure => figure.Id == waiting.Id);
            Assert.False((await hero.Do(new { type = "figure.move", figureId = waiting.Id, x = 4, y = 1 }, token)).Ok);
            Assert.False((await officer.Do(new { type = "figure.move", figureId = waiting.Id, x = 4, y = 1 }, token)).Ok);
            var deployed = await officer.Apply(new { type = "figure.move", figureId = waiting.Id, x = 4, y = 1, reason = "补记剧本布置" }, token);
            Assert.Contains((await hero.View(view => view.Seq == deployed.Seq, token)).Figures, figure => figure.Id == waiting.Id);
            await hero.Apply(new { type = "undo" }, token);
            await hero.Apply(new { type = "undo" }, token);
            await hero.Apply(new { type = "undo" }, token);
            opened = await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            Assert.False((await officer.Do(new { type = "story.trigger", eventId = "inspection" }, token)).Ok);
            await hero.Apply(new { type = "door.toggle", doorId = "north" }, token);
            await officer.Apply(new { type = "story.trigger", eventId = "inspection" }, token);
            await hero.Apply(new { type = "activation.start", groupId = scout.GroupId, figureId = scout.Id }, token);
            var signaled = await hero.Apply(new
            {
                type = "token.interact", tokenId = opened.Tokens.Single(item => item.DefId == "beacon").Id, figureId = scout.Id
            }, token);
            Assert.Contains(signaled.Log, entry => entry.Seq == signaled.Seq && entry.Text.Contains("拆除北门"));
            Assert.DoesNotContain(signaled.Map.Edges, edge => edge.Kind == "door");
            Assert.DoesNotContain(signaled.Story!.Objectives, item => item.Id == "relay");
            var crate = Assert.Single(signaled.Tokens);
            await hero.Apply(new { type = "token.remove", tokenId = crate.Id, reason = "claimed" }, token);
            var ended = await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 6, y = 3, reason = "复现剧本站位" }, token);
            Assert.Equal("recovered", ended.Story?.Result?.Id);
            var experience = ended.Story!.Result!.RewardPreview!.Sides.P2.Values;
            Assert.Equal(2, experience.Length);
            Assert.All(experience, value => Assert.Equal(1, value.Value));
            await Confirm(ended);

            using var candidates = await officerHttp.PutAsJsonAsync($"{path}/story/side-choices", new { missionIds = new[] { "relay" } }, token);
            candidates.EnsureSuccessStatusCode();
            var secondRoom = await Open("relay");
            var sideStart = await hero.Invoke<TableView>("JoinRoom", [secondRoom, hero.PlayerId, "运输队"], token);
            var sideOfficer = await officer.Invoke<TableView>("JoinRoom", [secondRoom, officer.PlayerId, "守卫"], token);
            Assert.Equal("p1", sideOfficer.You);
            Assert.Equal("p2", sideStart.You);
            Assert.Equal(2, sideStart.Story?.MissionNo);
            await hero.Apply(new { type = "activation.start", groupId = Scout(sideStart).GroupId }, token);
            await hero.Apply(new { type = "token.interact", tokenId = Assert.Single(sideStart.Tokens).Id, figureId = Scout(sideStart).Id }, token);
            await hero.Apply(new { type = "round.end" }, token);
            var sideEnd = await officer.Apply(new { type = "round.statusDone" }, token);
            Assert.Equal("online", sideEnd.Story?.Result?.Id);
            Assert.Equal("补给路线恢复了。", sideEnd.Story?.Result?.Epilogue?.TextZh);
            await Confirm(sideEnd);
        }
        else
        {
            await officer.Apply(new { type = "figure.defeat", figureId = scout.Id }, token);
            var held = await officer.Apply(new { type = "figure.defeat", figureId = porter.Id }, token);
            Assert.Equal("held", held.Story?.Result?.Id);
            await Confirm(held);
            using var denied = await http.PostAsJsonAsync("/api/rooms",
                new { name = "中继站", mode = "campaign", campaignId, missionId = "relay" }, token);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        }

        var finished = (await http.GetFromJsonAsync<JsonObject>(path, token))!;
        Assert.Equal(recover ? "p2" : "p1", (string?)finished["story"]?["campaignWinner"]);
        Assert.Empty(finished["story"]!["next"]!.AsArray());
        Assert.Equal(recover ? 2 : 1, finished["tasks"]!.AsArray().Count);
    }
}

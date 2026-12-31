using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class HeroActivationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task StoryCampaignRejectsInvalidHeroCount(int? count)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        using var imported = await StoryDataTests.Import(http, await StoryDataTests.StoryPackage(http));
        imported.EnsureSuccessStatusCode();
        http.DefaultRequestHeaders.Add("X-Player-Id", Guid.NewGuid().ToString());

        using var response = await CreateCampaign(http, count, "depot", CancellationToken.None);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("战役需要 2～4 名英雄", (string?)error!["error"]);

        using var ordinary = await CreateCampaign(http, count, null, CancellationToken.None);
        Assert.Equal(HttpStatusCode.Created, ordinary.StatusCode);
    }

    [Theory]
    [InlineData(2, 10)]
    [InlineData(3, 3)]
    [InlineData(4, 0)]
    [InlineData(3, 3, true)]
    [InlineData(2, 10, false, true)]
    [InlineData(3, 3, false, true)]
    [InlineData(2, 10, false, true, false, true)]
    [InlineData(2, 10, false, true, false, true, true)]
    [InlineData(3, 3, false, true, false, true)]
    [InlineData(3, 3, false, false, true)]
    [InlineData(2, 10, false, true, false, false, false, true)]
    [InlineData(3, 3, false, true, false, false, false, true)]
    public async Task HeroCardsApplyHealthAndActivationAtMissionStart(int count, int bonus, bool stackHealth = false,
        bool structured = false, bool transfer = false, bool choosePlacement = false, bool window = false, bool stowed = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var hero = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var health = (int)package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!["health"]!;
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"veteran-bonus","name":"资深巡查","deck":"奖励","side":"p2","preparation":{"heroMods":{"health":10,"activation":"extra"}}}
            """));
        package["cards"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"team-bonus","name":"协作巡查","deck":"奖励","side":"p2","preparation":{"heroMods":{"health":3,"activation":"rotatingExtra"}}}
            """));
        package["storybooks"]![0]!["preparation"]!["startingAwards"] = JsonNode.Parse("""
            [
              {"heroCount":2,"eachHeroCardIds":["veteran-bonus"]},
              {"heroCount":3,"eachHeroCardIds":["team-bonus"]}
            ]
            """);
        if (structured)
            package["effects"] = JsonNode.Parse("""
                [{"id":"veteran-opening","schemaVersion":1,"source":{"kind":"card","ref":"veteran-bonus"},
                  "mode":"triggered","timing":["mission.start"],"logZh":"资深巡查就位",
                  "operations":[
                    {"type":"modifyStat","stat":"health","delta":10,"target":{"kind":"self"},"duration":{"type":"task"}},
                    {"type":"extraActivation","action":"grant","target":{"kind":"self"}}
                  ]},
                  {"id":"team-opening","schemaVersion":1,"source":{"kind":"card","ref":"team-bonus"},
                   "mode":"triggered","timing":["mission.start"],"logZh":"协作巡查就位",
                   "operations":[
                     {"type":"modifyStat","stat":"health","delta":3,"target":{"kind":"self"},"duration":{"type":"task"}}
                   ]},
                  {"id":"first-round-check","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                   "mode":"triggered","timing":["round.start"],"logZh":"首轮就位",
                   "operations":[{"type":"resource","target":"p1","resourceId":"threat","delta":1}]}]
                """);
        if (stowed)
        {
            var units = package["units"]!.AsArray();
            units.Single(u => (string?)u!["id"] == "p2-unit-3")!["health"] = health = 10;
            units.Single(u => (string?)u!["id"] == "p1-unit-1")!["figures"] = 1;
            var script = package["scenarios"]![0]!["script"]!;
            script["setup"]!["groups"]![0]!["reserve"] = false;
            script["setup"]!["groups"]![0]!["regionId"] = "depot";
            script["events"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"return","name":"归队","when":{"type":"all","conditions":[
                  {"type":"timing","timing":"figure.defeated"},{"type":"figure","selector":{"groupRef":"guard"},"state":"defeated"}]},
                 "actions":[{"type":"hero.place","heroId":"scout","offMapOnly":true,"damage":10,
                   "placement":{"seat":"p2","origin":{"kind":"defeatedGroup","ref":"guard"},"within":0}}]}
                """));
            var effects = package["effects"]!.AsArray();
            effects[0]!["mode"] = "passive";
            effects[1]!["mode"] = "passive";
            effects.Add(JsonNode.Parse("""
                {"id":"drive","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"script","timing":["mission.start"],"operations":[
                   {"type":"setGroupController","groupRef":"guard","seat":"p2"},
                   {"type":"replaceActivation","from":"scout","groupRef":"guard"},
                   {"type":"returnGroup","groupRef":"scout"}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"stop","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["mission.event"],
                 "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"check"},
                 "operations":[{"type":"defeat","target":{"kind":"region","selector":"depot","objectKind":"figure"}}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"release","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                 "mode":"triggered","timing":["figure.defeated"],"operations":[{"type":"replaceActivation","from":"scout"}]}
                """));
        }
        if (transfer)
            package["effects"] = JsonNode.Parse("""
                [{"id":"handover","schemaVersion":1,"source":{"kind":"card","ref":"team-bonus"},
                  "mode":"triggered","timing":["activation.start"],
                  "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  "operations":[{"type":"choose","choiceId":"ally","required":true,"prompt":"转交标记",
                    "source":{"kind":"ally","objectKind":"figure"}},
                    {"type":"extraActivation","action":"transfer","from":{"kind":"self"},
                      "target":{"kind":"context","selector":"choice.ally","objectKind":"figure"}}]}]
                """);
        if (stackHealth)
        {
            var reward = package["cards"]!.AsArray().Single(card => (string?)card!["id"] == "reward")!;
            reward["preparation"] = JsonNode.Parse("""{"heroMods":{"health":2}}""");
            package["storybooks"]![0]!["preparation"]!["startingAwards"]![1]!["eachHeroCardIds"]!.AsArray().Add("reward");
        }

        if (choosePlacement)
            package["scenarios"]!.AsArray().Single(s => (string?)s!["id"] == "supplies")!["script"]!["chooseOpeningHeroPlacement"] = true;
        if (window)
        {
            var setupScript = package["scenarios"]!.AsArray().Single(s => (string?)s!["id"] == "supplies")!["script"]!["setup"]!;
            setupScript["beforeHeroPlacementCount"] = 1;
            setupScript["actions"] = JsonNode.Parse("""[{"type":"deploy.openWindow"}]""");
        }
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        using var created = await CreateCampaign(http, count, "depot", token);
        created.EnsureSuccessStatusCode();
        var campaignId = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        var prepPath = $"/api/campaigns/{campaignId}/preparation";
        using var setup = await http.PostAsJsonAsync($"{prepPath}/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        using var opened = await http.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId, missionId = "first", version = 1 }, token);
        opened.EnsureSuccessStatusCode();
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        if (window)
        {
            var importedPackage = await http.GetFromJsonAsync<JsonObject>($"/api/packages/{package["id"]}", token);
            Assert.NotNull(importedPackage!["effects"]);
            foreach (var url in new[] { $"/api/rooms/{roomId}/package", $"/api/campaigns/{campaignId}/package" })
                Assert.False((await http.GetFromJsonAsync<JsonObject>(url, token))!.ContainsKey("effects"));
        }
        var initial = await officer.Connect(roomId, "守卫", token);
        var placing = await hero.Join(roomId, "巡查队", "p2", token);
        if (choosePlacement)
        {
            void CheckPreview()
            {
                foreach (var view in new[] { initial, placing })
                {
                    var heroes = view.Figures.Where(f => f.Owner == "p2").ToArray();
                    Assert.Equal(count, heroes.Length);
                    Assert.All(heroes, f => Assert.Equal(health + bonus, f.Health));
                    Assert.Equal(4, view.Groups.Where(g => g.Owner == "p2").Sum(g => g.ActivationTokens));
                }
            }
            if (window)
            {
                Assert.Equal("p1", initial.Action.DeploymentWindowSeat);
                CheckPreview();
                initial = await officer.Apply(new { type = "status.deployDone" }, token);
                placing = await hero.View(v => v.Seq == initial.Seq, token);
            }
            Assert.NotNull(placing.Action.Choice);
            CheckPreview();
            while (placing.Action.Choice is { } choice)
                placing = await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id, placing.Seq,
                    optionId = choice.Options!.First().Id, requestId = Guid.NewGuid() }, token);
            initial = await officer.View(v => v.Seq == placing.Seq, token);
        }

        if (stowed)
        {
            var crew = placing.Groups.Where(g => g.UnitDefId == "p2-unit-3").ToArray();
            var driver = crew[0];
            var vehicle = Assert.Single(placing.Groups, g => g.UnitDefId == "p1-unit-1");
            var figure = Assert.Single(placing.Figures, f => f.GroupId == driver.Id);
            Assert.Null(figure.X);
            Assert.Equal(health + bonus, figure.Health);
            Assert.Equal(2, driver.ActivationTokens);
            Assert.Equal(4, crew.Sum(g => g.ActivationTokens));

            var started = await hero.Apply(new { type = "activation.start", groupId = driver.Id }, token);
            Assert.Equal(vehicle.Id, started.Activation?.ActingGroupId);
            var ended = await hero.Apply(new { type = "activation.end" }, token);
            Assert.Equal(1, ended.Groups.Single(g => g.Id == driver.Id).ActivationsUsed);
            foreach (var teammate in crew.Skip(1))
            {
                await hero.Apply(new { type = "activation.start", groupId = teammate.Id }, token);
                await hero.Apply(new { type = "activation.end" }, token);
            }
            var again = await hero.Apply(new { type = "activation.start", groupId = driver.Id }, token);
            Assert.Equal(vehicle.Id, again.Activation?.ActingGroupId);
            Assert.Equal(started.Round, again.Round);
            Assert.Equal(1, again.Groups.Single(g => g.Id == driver.Id).ActivationsUsed);
            var result = await officer.Apply(new { type = "story.trigger", eventId = "check" }, token);
            Assert.True(result.Figures.Single(f => f.GroupId == vehicle.Id).Defeated);
            var returned = result.Figures.Single(f => f.Id == figure.Id);
            Assert.Equal((1, 1), (returned.X, returned.Y));
            Assert.Equal(health + bonus, returned.Health);
            Assert.Equal(10, returned.Damage);
            Assert.False(returned.IsWounded);
            var spent = result.Groups.Single(g => g.Id == driver.Id);
            Assert.Equal(2, spent.ActivationTokens);
            // 三人局这次正是全队第四次激活，进入部署阶段时各组的已用数一起清零。
            if (count == 3)
            {
                Assert.Equal("status", result.Phase);
                Assert.All(result.Groups, group => Assert.Equal(0, group.ActivationsUsed));
            }
            else
                Assert.Equal(2, spent.ActivationsUsed);
            Assert.Contains(result.Log, line => line.Text.StartsWith("放置 ") && line.Text.EndsWith("落在第 2 行第 2 列")
                && !line.Text.Contains("仓库"));
            return;
        }
        var groups = initial.Groups.Where(group => group.Owner == "p2").ToArray();
        Assert.Equal(count, groups.Length);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index];
            var figure = Assert.Single(initial.Figures, figure => figure.GroupId == group.Id);
            var totalBonus = bonus + (stackHealth ? 2 : 0);
            Assert.Equal(totalBonus == 0 ? null : health + totalBonus, figure.Health);
            Assert.Equal(0, figure.Damage);
            Assert.Equal(count == 2 || count == 3 && index == 0 ? 2 : 1, group.ActivationTokens);
            Assert.Equal(0, group.ActivationsUsed);
        }

        if (choosePlacement)
        {
            Assert.All(placing.Figures.Where(f => f.Owner == "p2"), f => Assert.Equal(health + bonus, f.Health));
            Assert.Equal(4, placing.Groups.Where(g => g.Owner == "p2").Sum(g => g.ActivationTokens));
            return;
        }

        if (structured)
            Assert.Equal(count == 3
                    ? ["协作巡查就位", "协作巡查就位", "协作巡查就位", "首轮就位"]
                    : ["资深巡查就位", "资深巡查就位", "首轮就位"],
                initial.Log.Select(entry => entry.Text.Split("生效，").Last().TrimEnd('。'))
                    .Where(text => text is "资深巡查就位" or "协作巡查就位" or "首轮就位"));

        if (structured)
        {
            var ended = await officer.Apply(new { type = "story.end", resultId = "done" }, token);
            foreach (var before in initial.Figures.Where(f => f.Owner == "p2"))
                Assert.Equal(before.Health, ended.Figures.Single(f => f.Id == before.Id).Health);
            await officer.Apply(new { type = "undo" }, token);
        }

        if (count != 3 || stackHealth)
            return;

        var groupId = groups[0].Id;
        if (transfer)
        {
            var start = await hero.Apply(new { type = "activation.start", groupId }, token);
            var moved = await hero.Apply(new { type = "choice.resolve", choiceId = start.Action.Choice!.Id,
                optionId = groups[1].FigureIds[0], seq = start.Seq, requestId = "handover" }, token);
            Assert.DoesNotContain(moved.Action.Available, o => o.Reselect);
            Assert.False((await hero.Do(new { type = "activation.start", groupId = groups[1].Id }, token)).Ok);
            Assert.Equal(groups[1].Id, Assert.Single(moved.Groups, g => g.ActivationTokens == 2).Id);
            await using var restarted = new TactableApp(app.DataPath);
            await using var reader = new TableSession(restarted, hero.PlayerId);
            await using var commander = new TableSession(restarted, officer.PlayerId);
            await reader.Connect(roomId, "巡查队", token);
            await commander.Connect(roomId, "守卫", token);
            await reader.Apply(new { type = "round.end" }, token);
            var request = await commander.Apply(new { type = "round.statusDone" }, token);
            var choice = (await reader.View(v => v.Seq == request.Seq && v.Action.Choice?.Options is not null, token)).Action.Choice!;
            Assert.Equal(new[] { groups[0].Id, groups[2].Id }, choice.Options!.Select(o => o.Id));
            var next = await reader.Apply(new { type = "choice.resolve", choiceId = choice.Id,
                optionId = groups[2].Id, seq = request.Seq, requestId = "rotate" }, token);
            Assert.Equal(groups[2].Id, Assert.Single(next.Groups, g => g.ActivationTokens == 2).Id);
            var restored = await reader.Apply(new { type = "undo" }, token);
            Assert.Equal(groups[1].Id, Assert.Single(restored.Groups, g => g.ActivationTokens == 2).Id);
            return;
        }

        const string firstHeroZone = "p2-hero-scout";
        const string secondHeroZone = "p2-hero-hero-2";
        await Exhaust(officer, initial, "p1-play");
        await Exhaust(hero, initial, firstHeroZone);
        await Exhaust(hero, initial, secondHeroZone);
        var picked = await hero.Apply(new { type = "activation.start", groupId }, token);
        Assert.False(CardIn(picked, firstHeroZone).Exhausted);
        var other = new { type = "activation.start", groupId = groups[1].Id };
        var changed = await hero.Apply(other, token);
        Assert.True(CardIn(changed, firstHeroZone).Exhausted);
        Assert.False(CardIn(changed, secondHeroZone).Exhausted);
        await hero.Apply(new { type = "undo" }, token);
        var direct = await hero.Apply(other, token);
        Assert.Equal(changed.Groups.Select(g => (g.ActivationsUsed, g.ActivationTokens)),
            direct.Groups.Select(g => (g.ActivationsUsed, g.ActivationTokens)));
        Assert.Equal(changed.Trackers, direct.Trackers);
        Assert.Equal(changed.Figures.SelectMany(f => f.Conditions), direct.Figures.SelectMany(f => f.Conditions));
        Assert.Equal(changed.Zones.SelectMany(z => z.Cards).Select(c => (c.Id, c.Exhausted)),
            direct.Zones.SelectMany(z => z.Cards).Select(c => (c.Id, c.Exhausted)));
        await hero.Apply(new { type = "undo" }, token);
        await hero.Apply(new { type = "group.setActivated", groupId, activated = true }, token);
        var tooSoon = await hero.Do(new { type = "activation.start", groupId }, token);
        Assert.False(tooSoon.Ok);
        Assert.Equal("请先让其他在场英雄完成第一次激活", tooSoon.Error);
        foreach (var otherHero in groups.Skip(1))
            await hero.Apply(new { type = "group.setActivated", groupId = otherHero.Id, activated = true }, token);
        var fourthActivation = await hero.Apply(new { type = "activation.start", groupId }, token);
        Assert.Equal(groupId, fourthActivation.Activation?.GroupId);
        var status = await hero.Apply(new { type = "activation.end" }, token);
        Assert.Null(status.Activation);
        Assert.Equal(groupId, Assert.Single(status.Groups, group => group.ActivationTokens == 2).Id);
        Assert.False(CardIn(status, "p1-play").Exhausted);

        var pending = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(1, pending.Round);
        Assert.True(pending.StatusEnding);
        Assert.Null(pending.Action.Choice?.Options);
        var chosen = await ChooseNext(pending, groups[2].Id, groups[0].Id);
        Assert.Equal(2, chosen.Round);
        Assert.False(chosen.StatusEnding);
        Assert.All(chosen.Groups, group =>
        {
            Assert.False(group.Activated);
            Assert.Equal(group.Id == groups[2].Id ? 2 : 1, group.ActivationTokens);
        });
        Assert.Contains(chosen.Log, entry => entry.Seq == chosen.Seq && entry.Text.Contains("额外激活标记交给"));
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal("status", undone.Phase);
        Assert.Equal(groupId, Assert.Single(undone.Groups, group => group.ActivationTokens == 2).Id);
        var second = await ChooseNext(await officer.Apply(new { type = "round.statusDone" }, token), groups[1].Id, groupId);
        Assert.Equal(groups[1].Id, Assert.Single(second.Groups, group => group.ActivationTokens == 2).Id);
        var third = await ChooseNext(await NextRound(), groups[2].Id, groups[1].Id);
        Assert.Equal(groups[2].Id, Assert.Single(third.Groups, group => group.ActivationTokens == 2).Id);
        var wrap = await ChooseNext(await NextRound(), groupId, groups[2].Id);
        Assert.Equal(groupId, Assert.Single(wrap.Groups, group => group.ActivationTokens == 2).Id);

        // 一名非持有者退出后，唯一在场的接收者应直接拿到标记。
        var leaving = groups[1].FigureIds[0];
        var hit = new { type = "figure.adjust", figureId = leaving, damage = health + bonus };
        var confirm = new { type = "figure.defeatConfirm", figureId = leaving };
        await hero.Apply(hit, token);
        var wounded = await hero.Apply(confirm, token);
        Assert.True(wounded.Figures.Single(figure => figure.Id == leaving).IsWounded);
        await hero.Apply(hit, token);
        var withdrawn = await hero.Apply(confirm, token);
        Assert.True(withdrawn.Figures.Single(figure => figure.Id == leaving).IsWithdrawn);
        var automatic = await NextRound();
        Assert.Equal(wrap.Round + 1, automatic.Round);
        Assert.Null(automatic.Action.Choice);
        Assert.Null((await hero.View(table => table.Seq == automatic.Seq, token)).Action.Choice);
        Assert.Equal(groups[2].Id, Assert.Single(automatic.Groups, group => group.ActivationTokens == 2).Id);
        Assert.Equal(1, automatic.Groups.Single(group => group.Id == groupId).ActivationTokens);
        var beforeHandover = await officer.Apply(new { type = "undo" }, token);
        Assert.Equal(wrap.Round, beforeHandover.Round);
        Assert.Equal("status", beforeHandover.Phase);
        Assert.Equal(groupId, Assert.Single(beforeHandover.Groups, group => group.ActivationTokens == 2).Id);
        Assert.Equal(1, beforeHandover.Groups.Single(group => group.Id == groups[2].Id).ActivationTokens);

        async Task<TableView> ChooseNext(TableView request, string next, string current)
        {
            var view = await hero.View(v => v.Seq == request.Seq && v.Action.Choice?.Options is not null, token);
            var choice = view.Action.Choice!;
            Assert.Equal(groups.Where(g => g.Id != current).Select(g => g.Id), choice.Options!.Select(o => o.Id));
            return await hero.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = next,
                seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        }

        CardView CardIn(TableView view, string zoneId) =>
            Assert.Single(view.Zones.Single(zone => zone.Id == zoneId).Cards,
                card => card.DefId == (zoneId == "p1-play" ? "class-start" : "hero-start"));

        Task<TableView> Exhaust(TableSession player, TableView view, string zoneId) =>
            player.Apply(new { type = "card.setExhausted", cardId = CardIn(view, zoneId).Id, exhausted = true }, token);

        async Task<TableView> NextRound()
        {
            await officer.Apply(new { type = "round.end" }, token);
            return await officer.Apply(new { type = "round.statusDone" }, token);
        }
    }

    [Fact]
    public async Task PlayersSeeCurrentActivationAndCanSpendTwoMarkersInOneRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var table = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        var groupId = Assert.Single(table.Groups).Id;
        var figureId = Assert.Single(table.Figures).Id;
        await red.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        Assert.False((await blue.Do(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token)).Ok);
        Assert.False((await red.Do(new { type = "group.setActivationTokens", groupId, tokens = 4 }, token)).Ok);
        await red.Apply(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token);

        var start = await red.Apply(new { type = "activation.start", groupId }, token);
        Assert.NotNull(start.Activation);
        Assert.Equal(groupId, start.Activation.GroupId);
        Assert.Equal(figureId, start.Activation.FigureId);
        Assert.Equal(2, start.Activation.ActionsLeft);
        Assert.Empty(start.Activation.DoneFigureIds);
        var visible = await blue.View(view => view.Seq == start.Seq, token);
        Assert.NotNull(visible.Activation);
        Assert.Equal(figureId, visible.Activation.FigureId);
        Assert.Equal("p1", visible.Activation.Seat);
        Assert.False((await red.Do(new { type = "activation.start", groupId }, token)).Ok);
        Assert.False((await blue.Do(new { type = "activation.end" }, token)).Ok);
        Assert.False((await red.Do(new { type = "activation.setActions", actionsLeft = -1 }, token)).Ok);
        var spent = await red.Apply(new { type = "activation.setActions", actionsLeft = 0 }, token);
        Assert.Equal(0, spent.Activation?.ActionsLeft);
        var restored = await red.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        Assert.Equal(1, restored.Activation?.ActionsLeft);
        Assert.Equal(0, (await blue.Apply(new { type = "undo" }, token)).Activation?.ActionsLeft);

        var first = await red.Apply(new { type = "activation.end" }, token);
        Assert.Null(first.Activation);
        Assert.False(Assert.Single(first.Groups).Activated);
        Assert.Equal(1, Assert.Single(first.Groups).ActivationsUsed);
        await red.Apply(new { type = "activation.start", groupId }, token);
        var second = await red.Apply(new { type = "activation.end" }, token);
        Assert.True(Assert.Single(second.Groups).Activated);
        Assert.Equal(2, Assert.Single(second.Groups).ActivationsUsed);
        Assert.Contains(second.Log, entry => entry.Seq == second.Seq && entry.Text.Contains("激活 2/2"));
        Assert.False((await red.Do(new { type = "activation.start", groupId }, token)).Ok);
        Assert.Equal(2, Assert.Single((await red.Apply(new { type = "group.setActivated", groupId, activated = true }, token)).Groups).ActivationsUsed);

        var reset = await red.Apply(new { type = "group.setActivated", groupId, activated = false }, token);
        Assert.Equal(1, Assert.Single(reset.Groups).ActivationsUsed);
        var round = await red.Apply(new { type = "round.end" }, token);
        Assert.Null(round.Activation);
        Assert.Equal(0, Assert.Single(round.Groups).ActivationsUsed);
        Assert.Equal(2, Assert.Single(round.Groups).ActivationTokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreeFiguresReceiveTheirOwnActionsBeforePassingTheTurn(bool confirmDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var playerId = Guid.NewGuid().ToString();
        await using var player = new TableSession(app, playerId);
        var roomId = await TableSession.Create(http, token);
        await player.Join(roomId, "守卫", "p1", token);
        await using var enemy = new TableSession(app);
        await enemy.Join(roomId, "运输队", "p2", token);
        var enemyGroup = await enemy.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var targetFigureId = enemyGroup.Groups[^1].FigureIds[0];
        await enemy.Apply(new { type = "figure.move", figureId = targetFigureId, x = 2, y = 2 }, token);
        var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var group = created.Groups[^1];
        var (first, second, third) = (group.FigureIds[0], group.FigureIds[1], group.FigureIds[2]);
        await player.Apply(new { type = "figure.move", figureId = first, x = 1, y = 1 }, token);
        await player.Apply(new { type = "figure.move", figureId = second, x = 2, y = 1 }, token);
        Assert.False((await player.Do(new { type = "activation.start", groupId = group.Id, figureId = third }, token)).Ok);
        await player.Apply(new { type = "figure.move", figureId = third, x = 3, y = 1 }, token);
        var other = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        var outside = other.Groups.Last().FigureIds[0];
        await player.Apply(new { type = "figure.move", figureId = outside, x = 4, y = 1 }, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id, figureId = second }, token);
        Assert.NotNull(started.Activation);
        Assert.Equal(second, started.Activation.FigureId);
        Assert.Equal(2, started.Activation.ActionsLeft);
        Assert.Empty(started.Activation.DoneFigureIds);
        await player.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        Assert.False((await player.Do(new { type = "activation.figure", figureId = second }, token)).Ok);
        Assert.False((await player.Do(new { type = "activation.figure", figureId = outside }, token)).Ok);

        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.ActivationEnd, RuleHookScope.Mission, 0, "test.group.end", (rules, _) =>
        {
            if (rules.Board.ActionState.NextFigureId is not null)
                rules.Ask("p1", "group.end", "结束当前棋子的激活？", [new("ok", "结束")], "test.group.end");
        });
        hooks.RegisterChoice("test.group.end", (_, _, _) => { });
        var asked = await player.Apply(new { type = "activation.figure", figureId = first }, token);
        Assert.Equal("group.end", asked.Action.Choice!.Kind);
        Assert.Null(asked.Activation!.FigureId);

        await using var reconnected = new TableSession(app, playerId);
        var resumed = await reconnected.Connect(roomId, "守卫", token);
        Assert.Equal(asked.Action.Choice.Id, resumed.Action.Choice!.Id);
        var switched = await reconnected.Apply(new
        {
            type = "choice.resolve", choiceId = resumed.Action.Choice.Id, optionId = "ok", seq = resumed.Seq,
            requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.NotNull(switched.Activation);
        Assert.Equal(first, switched.Activation.FigureId);
        Assert.Equal(2, switched.Activation.ActionsLeft);
        Assert.Equal([second], switched.Activation.DoneFigureIds);
        Assert.Contains(switched.Log, log => log.Seq == switched.Seq && log.Text.Contains("本组第 2/3 个"));
        Assert.False((await player.Do(new { type = "activation.figure", figureId = second }, token)).Ok);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.NotNull(undone.Activation);
        Assert.Equal(second, undone.Activation.FigureId);
        Assert.Equal(1, undone.Activation.ActionsLeft);
        Assert.Empty(undone.Activation.DoneFigureIds);

        var waiting = await player.Apply(new
        {
            type = "attack.roll", attackerFigureId = second, targetFigureId,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        }, token);
        Assert.NotNull(waiting.Activation);
        Assert.Equal("p1", waiting.Action.ActiveSeat);
        Assert.Null(waiting.Activation.FigureId);
        Assert.Equal([second], waiting.Activation.DoneFigureIds);
        Assert.Equal(new[] { first, third }, Assert.Single(waiting.Action.Available).TargetIds);
        var next = await player.Apply(new { type = "activation.figure", figureId = first }, token);
        Assert.Equal(2, next.Action.ActionsLeft);
        Assert.Equal(0, next.Action.MovementPoints);
        if (confirmDamage)
            await player.Apply(new { type = "figure.adjust", figureId = first, damage = 3 }, token);
        var defeated = await player.Apply(new
        {
            type = confirmDamage ? "figure.defeatConfirm" : "figure.defeat", figureId = first
        }, token);
        Assert.NotNull(defeated.Activation);
        Assert.Null(defeated.Activation.FigureId);
        Assert.Equal("p1", defeated.Action.ActiveSeat);
        var last = await player.Apply(new { type = "activation.figure", figureId = third }, token);
        Assert.NotNull(last.Activation);
        Assert.Equal(third, last.Activation.FigureId);
        Assert.Equal(2, last.Activation.ActionsLeft);
        Assert.Equal([second, first], last.Activation.DoneFigureIds);
        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.Null(ended.Activation);
        Assert.Equal("p2", ended.Action.ActiveSeat);
        Assert.Equal(1, ended.Groups.Single(item => item.Id == group.Id).ActivationsUsed);
    }

    [Fact]
    public async Task OldActivationSnapshotRestoresRemainingActionsOnFirstDeployedFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            roomId = await TableSession.Create(http, token);
            await using var player = new TableSession(app, playerId);
            await player.Join(roomId, "守卫", "p1", token);
            var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
            var group = Assert.Single(created.Groups);
            figureId = group.FigureIds[1];
            await player.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
            var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
            Assert.Equal(figureId, started.Activation?.FigureId);
            await player.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        }

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString());
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE rooms
            SET snapshot = json_remove(snapshot, '$.board.activation.figureId', '$.board.activation.doneFigureIds', '$.board.actionState')
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", roomId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(token));

        await using var restarted = new TactableApp(storage.DataPath);
        await using var reconnected = new TableSession(restarted, playerId);
        var resumed = await reconnected.Connect(roomId, "守卫", token);
        Assert.NotNull(resumed.Activation);
        Assert.Equal(figureId, resumed.Activation.FigureId);
        Assert.Equal(1, resumed.Activation.ActionsLeft);
        Assert.Empty(resumed.Activation.DoneFigureIds);
        Assert.Equal(0, resumed.Action.MovementPoints);
        Assert.Equal(0, resumed.Action.StrainMoveUses);
        await reconnected.Apply(new { type = "activation.setActions", actionsLeft = 0 }, token);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void OldGroupSnapshotsPreserveActivatedState(bool activated, int used)
    {
        var old = new { id = "guard", owner = "p1", unitDefId = "guard", label = "守卫", activated, figureIds = Array.Empty<string>() };
        var group = JsonSerializer.Deserialize<GroupView>(JsonSerializer.Serialize(old), JsonSerializerOptions.Web)!;
        Assert.Equal(1, group.ActivationTokens);
        Assert.Equal(used, group.ActivationsUsed);
        Assert.Equal(activated, group.Activated);
    }

    private static Task<HttpResponseMessage> CreateCampaign(HttpClient http, int? count, string? storybookId, CancellationToken token)
    {
        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        return http.PostAsJsonAsync("/api/campaigns", new
        {
            name = "补给点行动", packageId = "story-test", storybookId, seat = "p1",
            heroes = count is { } number ? StoryDataTests.Heroes(number) : null,
            sides = new { p1 = side, p2 = side }
        }, token);
    }
}

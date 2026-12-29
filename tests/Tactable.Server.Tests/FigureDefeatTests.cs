using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class FigureDefeatTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeroWoundsWithdrawsAndStillReceivesSettlement(bool bonus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var officer = new TableSession(app);
        await using var heroes = new TableSession(app);
        http.DefaultRequestHeaders.Add("X-Player-Id", officer.PlayerId);
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        unit["health"] = 8;
        unit["strain"] = 5;
        unit["attributes"] = JsonNode.Parse("""{"strength":["strike","aim"]}""");
        unit["wounded"] = JsonNode.Parse("""
            {"health":6,"strain":3,"speed":2,"attack":{"type":"melee","dice":["strike"]},"defense":["guard"],
             "attributes":{"strength":["strike"]},"surges":[],"textZh":"检查装备。"}
            """);
        if (bonus)
        {
            var card = package["cards"]!.AsArray().Single(item => (string?)item!["id"] == "reward")!;
            card["preparation"] = JsonNode.Parse("""{"heroMods":{"health":10,"activation":"extra"}}""");
        }
        package["scenarios"]![0]!["script"]!["events"] = JsonNode.Parse("""
            [
              {"id":"withdrawal","name":"一名队员退出","story":{"text":"一名队员退出"},"when":{"type":"figure","selector":{"heroes":true},"state":"withdrawn"}},
              {"id":"all-wounded","name":"全体负伤","when":{"type":"figure","selector":{"heroes":true,"match":"all"},
                "state":"wounded"},"actions":[{"type":"mission.end","resultId":"done"}]}
            ]
            """);
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        var definitions = await http.GetFromJsonAsync<JsonObject>("/api/packages/story-test", token);
        var woundedDef = definitions!["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!["wounded"]!;
        Assert.Equal(2, (int)woundedDef["speed"]!);
        Assert.Equal("strike", (string?)Assert.Single(woundedDef["attributes"]!["strength"]!.AsArray()));
        Assert.Equal("guard", (string?)Assert.Single(woundedDef["defense"]!.AsArray()));
        Assert.Equal("检查装备。", (string?)woundedDef["textZh"]);

        var side = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
        using var created = await http.PostAsJsonAsync("/api/campaigns",
            new { name = "巡查", packageId = "story-test", storybookId = "depot", seat = "p1",
                heroes = StoryDataTests.Heroes(), sides = new { p1 = side, p2 = side } }, token);
        created.EnsureSuccessStatusCode();
        var campaignId = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
        using var setup = await http.PostAsJsonAsync($"/api/campaigns/{campaignId}/preparation/setup",
            new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
        setup.EnsureSuccessStatusCode();
        using var opened = await http.PostAsJsonAsync("/api/rooms",
            new { name = "补给点", mode = "campaign", campaignId, missionId = "first", version = 1 }, token);
        opened.EnsureSuccessStatusCode();
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        await officer.Connect(roomId, "指挥官", token);
        var initial = await heroes.Join(roomId, "巡查队", "p2", token);
        var first = initial.Figures.First(figure => figure.Owner == "p2");
        var second = initial.Figures.Last(figure => figure.Owner == "p2");
        var figureId = first.Id;
        var groupId = first.GroupId;
        var guard = await officer.Apply(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Figures[^1].Id, x = 4, y = 1, reason = "补记剧本布置" }, token);
        const string zoneId = "p2-hero-scout";
        var cardId = initial.Zones.Single(zone => zone.Id == zoneId).Cards.First().Id;
        await heroes.Apply(new { type = "card.move", cardId, toZoneId = "p2-play" }, token);
        Assert.False((await heroes.Do(new { type = "figure.defeatConfirm", figureId }, token)).Ok);
        var active = await heroes.Apply(new { type = "activation.start", groupId, figureId }, token);
        Assert.Equal(figureId, active.Activation?.FigureId);
        var full = await officer.Apply(new { type = "figure.adjust", figureId, damage = bonus ? 18 : 8, strain = 5 }, token);
        Assert.Contains(full.Log, entry => entry.Changes?.Any(c =>
            c.Kind == "strain" && c.FigureId == figureId && c.Amount == 5) == true);
        Assert.False(full.Figures.Single(figure => figure.Id == figureId).IsWounded);
        Assert.Equal(figureId, full.PendingDefeat?.FigureId);
        Assert.Equal(full.PendingDefeat, (await heroes.View(view => view.Seq == full.Seq, token)).PendingDefeat);
        var wounded = await heroes.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        var woundedFigure = wounded.Figures.Single(figure => figure.Id == figureId);
        Assert.True(woundedFigure.IsWounded);
        Assert.Contains(wounded.Log, entry => entry.Changes?.Any(c => c.Kind == "wound" && c.FigureId == figureId) == true);
        var withoutSecond = await officer.Apply(new { type = "group.remove", groupId = second.GroupId }, token);
        Assert.DoesNotContain(withoutSecond.Figures, figure => figure.Id == second.Id);
        Assert.Null(withoutSecond.Story!.Result);
        Assert.DoesNotContain(withoutSecond.Story.Events, entry => entry.Id == "all-wounded");
        var restoredSecond = await officer.Apply(new { type = "undo" }, token);
        Assert.Contains(restoredSecond.Figures, figure => figure.Id == second.Id && !figure.IsWounded);

        var ally = await heroes.Apply(new { type = "group.create", unitDefId = "p2-unit-3", owner = "p2" }, token);
        var allyId = ally.Groups[^1].FigureIds.Single();
        Assert.Equal(bonus ? 16 : 6, woundedFigure.Health);
        Assert.Equal(0, woundedFigure.Damage);
        Assert.Equal(3, woundedFigure.Strain);
        Assert.Equal(first.X, woundedFigure.X);
        Assert.Null(wounded.PendingDefeat);
        Assert.Null(wounded.Activation);
        Assert.Equal("p1", wounded.ActivationTurn);
        Assert.Equal(1, wounded.Groups.Single(group => group.Id == groupId).ActivationsUsed);
        var rolled = await heroes.Apply(new { type = "attack.roll", attackerFigureId = figureId, targetFigureId = second.Id,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        Assert.False(rolled.Rolls.Last().Measure!.Ranged);

        Assert.False((await heroes.Do(new { type = "figure.strain", figureId, amount = 1, mode = "pay" }, token)).Ok);
        var secondDefeat = await officer.Apply(new { type = "figure.strain", figureId, amount = bonus ? 16 : 6, mode = "suffer" }, token);
        Assert.Equal(3, secondDefeat.Figures.Single(figure => figure.Id == figureId).Strain);
        Assert.Equal(figureId, secondDefeat.PendingDefeat?.FigureId);
        var withdrawn = await heroes.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        var removed = withdrawn.Figures.Single(figure => figure.Id == figureId);
        Assert.True(removed.IsWithdrawn);
        Assert.True(removed.IsWounded);
        Assert.True(removed.Defeated);
        Assert.Null(removed.X);
        Assert.Null(removed.Y);
        Assert.Equal(0, withdrawn.Groups.Single(group => group.Id == groupId).ActivationTokens);
        Assert.True(withdrawn.Zones.Single(zone => zone.Id == zoneId).Disabled);
        Assert.True(withdrawn.Zones.SelectMany(zone => zone.Cards).Single(card => card.Id == cardId).Disabled);
        Assert.False((await heroes.Do(new { type = "card.setExhausted", cardId, exhausted = true }, token)).Ok);
        Assert.False((await heroes.Do(new { type = "activation.start", groupId }, token)).Ok);
        Assert.False((await heroes.Do(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token)).Ok);
        Assert.False((await heroes.Do(new { type = "figure.move", figureId, x = 1, y = 1 }, token)).Ok);
        Assert.Contains(withdrawn.Story!.Events, entry => entry.Id == "withdrawal");

        var undone = await heroes.Apply(new { type = "undo" }, token);
        Assert.Equal(figureId, undone.PendingDefeat?.FigureId);
        Assert.False(undone.Figures.Single(figure => figure.Id == figureId).IsWithdrawn);
        Assert.False(undone.Zones.Single(zone => zone.Id == zoneId).Disabled);
        Assert.False(undone.Zones.SelectMany(zone => zone.Cards).Single(card => card.Id == cardId).Disabled);
        Assert.DoesNotContain(undone.Story!.Events, entry => entry.Id == "withdrawal");
        await heroes.Apply(new { type = "figure.defeatConfirm", figureId }, token);

        Assert.False((await heroes.Do(new { type = "figure.strain", figureId, amount = 1, mode = "recover" }, token)).Ok);
        await officer.Apply(new { type = "round.end" }, token);
        var nextRound = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(0, nextRound.Groups.Single(group => group.Id == groupId).ActivationTokens);

        await officer.Apply(new { type = "figure.adjust", figureId = second.Id, damage = bonus ? 18 : 8 }, token);
        var ended = await heroes.Apply(new { type = "figure.defeatConfirm", figureId = second.Id }, token);
        Assert.Contains(ended.Story!.Events, entry => entry.Id == "all-wounded");
        Assert.Contains(ended.Figures, figure => figure.Id == allyId && !figure.IsWounded);
        var choice = Assert.IsType<ChoiceView>(ended.Action.Choice);
        Assert.Equal("campaign.reward", choice.Kind);
        Assert.Null(choice.WaitText);
        Assert.Equal("选奖励", (await officer.View(v => v.Seq == ended.Seq, token)).Action.Choice?.WaitText);
        var selected = await heroes.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, seq = ended.Seq,
            requestId = "reward-scout", optionId = "hero:scout"
        }, token);
        var preview = selected.Story!.Result!.RewardPreview!;
        Assert.Equal("scout", Assert.Single(preview.CardGrants!).HeroId);
        await heroes.Apply(new
        {
            type = "campaign.settle", campaignVersion = selected.CampaignVersion, sides = preview.Sides
        }, token);
        var campaign = (await http.GetFromJsonAsync<JsonObject>($"/api/campaigns/{campaignId}", token))!;
        Assert.Equal(2, campaign["ownedCards"]!.AsArray().Count(card => (string?)card!["cardDefId"] == "reward"
            && (string?)card["heroId"] == "scout"));

        using var heroHttp = app.CreateClient();
        heroHttp.DefaultRequestHeaders.Add("X-Player-Id", heroes.PlayerId);
        var finishPath = $"/api/campaigns/{campaignId}/preparation/finish";
        using var upgrade = await heroHttp.PostAsJsonAsync(finishPath + "-class", new { version = (int)campaign["version"]! }, token);
        upgrade.EnsureSuccessStatusCode();
        var upgraded = (await upgrade.Content.ReadFromJsonAsync<JsonObject>(token))!;
        using var heroFinished = await heroHttp.PostAsJsonAsync(finishPath, new { version = (int)upgraded["version"]! }, token);
        heroFinished.EnsureSuccessStatusCode();
        var heroFinishedCampaign = (await heroFinished.Content.ReadFromJsonAsync<JsonObject>(token))!;
        using var officerFinished = await http.PostAsJsonAsync(finishPath,
            new { version = (int)heroFinishedCampaign["version"]! }, token);
        officerFinished.EnsureSuccessStatusCode();
        using var nextRoom = await http.PostAsJsonAsync("/api/rooms", new
        {
            name = "下一段巡线", campaignId, mode = "campaign", missionId = "next"
        }, token);
        nextRoom.EnsureSuccessStatusCode();
        var nextRoomId = (string)(await nextRoom.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
        var next = await heroes.Invoke<TableView>("JoinRoom", [nextRoomId, heroes.PlayerId, "巡线队"], token);
        var returningHeroes = next.Figures.Where(figure => figure.UnitDefId == "p2-unit-3").ToArray();
        Assert.Equal(2, returningHeroes.Length);
        Assert.All(returningHeroes, figure =>
        {
            Assert.False(figure.IsWounded);
            Assert.False(figure.IsWithdrawn);
            Assert.Equal(0, figure.Damage);
            Assert.Equal(0, figure.Strain);
            Assert.NotNull(figure.X);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CampaignWithoutStoryUsesEnduranceForManualDefeat(bool hasEndurance)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<JsonObject>("/api/packages/demo", token))!;
        package["id"] = "manual-defeat";
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
        if (hasEndurance)
            unit["strain"] = 4;
        using var imported = await http.PutAsJsonAsync("/api/packages/manual-defeat", package, token);
        imported.EnsureSuccessStatusCode();
        await using var player = new TableSession(app);
        var room = await TableSession.Create(http, token, "campaign", "manual-defeat");
        await player.Join(room, "巡查", "p2", token);
        var group = await player.Apply(new { type = "group.create", unitDefId = "p2-unit-3", owner = "p2" }, token);
        var figure = Assert.Single(group.Figures);
        var figureId = figure.Id;
        await player.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        // 留一组可激活棋子，避免自动进入状态阶段刷新激活标记。
        var allies = await player.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        await player.Apply(new { type = "figure.move", figureId = allies.Figures[^1].Id, x = 3, y = 1 }, token);
        await player.Apply(new { type = "activation.start", groupId = figure.GroupId }, token);
        await player.Apply(new { type = "figure.adjust", figureId, damage = 8 }, token);
        var first = await player.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        var changed = first.Figures.Single(item => item.Id == figureId);
        Assert.Equal(hasEndurance, changed.IsWounded);
        Assert.Equal(!hasEndurance, changed.Defeated);
        Assert.Null(first.Activation);
        Assert.Equal(1, first.Groups.Single(item => item.Id == figure.GroupId).ActivationsUsed);
        if (!hasEndurance)
            return;

        Assert.Equal(1, changed.X);
        Assert.Equal(0, changed.Damage);
        await player.Apply(new { type = "figure.adjust", figureId, damage = 8 }, token);
        var second = await player.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        Assert.True(second.Figures.Single(item => item.Id == figureId).IsWithdrawn);
        Assert.Equal(0, second.Groups.Single(item => item.Id == figure.GroupId).ActivationTokens);
        Assert.False((await player.Do(new { type = "figure.restore", figureId }, token)).Ok);
        var restored = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(figureId, restored.PendingDefeat?.FigureId);
        Assert.False(restored.Figures.Single(item => item.Id == figureId).IsWithdrawn);
    }

    [Fact]
    public async Task AttackDamagePromptsBeforeDiscardingAnOrdinaryFiguresDamageAndConditions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        await using var player = new TableSession(app);
        await player.Join(await TableSession.Create(http, token), "巡查", "p1", token);
        var created = await player.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var target = created.Figures[0].Id;
        var attacker = created.Figures[1].Id;
        await player.Apply(new { type = "figure.move", figureId = target, x = 1, y = 1 }, token);
        await player.Apply(new { type = "figure.move", figureId = attacker, x = 2, y = 1 }, token);
        var groupId = created.Figures[0].GroupId;
        await player.Apply(new { type = "activation.start", groupId, figureId = attacker }, token);
        await player.Apply(new { type = "figure.adjust", figureId = target, conditionsAdd = new[] { "stun" } }, token);
        var rolled = await player.Apply(new { type = "attack.roll", attackerFigureId = attacker, targetFigureId = target,
            attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        var rollId = rolled.Rolls.Last().Id;
        await player.Apply(new { type = "roll.modify", rollId, damage = 3, accuracy = 2 }, token);
        var damaged = await player.Apply(new { type = "attack.apply", rollId }, token);
        Assert.Equal(target, damaged.PendingDefeat?.FigureId);
        Assert.Equal(1, damaged.Figures.Single(figure => figure.Id == target).X);
        var removed = await player.Apply(new { type = "figure.defeatConfirm", figureId = target }, token);
        var defeated = removed.Figures.Single(figure => figure.Id == target);
        Assert.True(defeated.Defeated);
        Assert.Null(defeated.X);
        Assert.Equal(0, defeated.Damage);
        Assert.Empty(defeated.Conditions);
        Assert.Null(removed.PendingDefeat);
        Assert.Equal(groupId, removed.Activation?.GroupId);
        Assert.Equal(attacker, removed.Activation?.FigureId);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(target, undone.PendingDefeat?.FigureId);
        Assert.Equal("stun", Assert.Single(undone.Figures.Single(figure => figure.Id == target).Conditions));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoomSnapshotsRepairFlagOnlyWithdrawalAndPreserveMarkersIssuedAfterWithdrawal(bool alreadyWithdrawn)
    {
        var board = JsonSerializer.Deserialize<BoardState>("""
            {"map":{},"round":1,"initiative":"p2","story":{"heroGroups":["hero-group"]},
              "groups":[{"id":"hero-group","owner":"p2","figureIds":["hero-figure"]}],
              "figures":[{"id":"hero-figure","groupId":"hero-group","x":1,"y":1,"flags":{"withdrawn":true}}],
              "zones":[{"id":"p2-hero-scout","cards":[{"id":"card"}]}]}
            """, JsonSerializerOptions.Web)!;
        Assert.Equal(1, Assert.Single(board.Groups).ActivationTokens);
        var hero = Assert.Single(board.Figures);
        Assert.Null(hero.Health);
        Assert.False(Assert.Single(board.Zones).Disabled);
        if (alreadyWithdrawn)
            board.Figures[0] = hero with
            {
                Defeated = true, X = null, Y = null, Markers = [new("badge", "徽记", 1)]
            };

        BoardActions.RepairLegacyWithdrawals(board);
        Assert.Null(Assert.Single(board.Figures).X);
        Assert.Equal(alreadyWithdrawn, board.Figures[0].Markers?.Any(marker => marker.Id == "badge") == true);
        Assert.Equal(0, Assert.Single(board.Groups).ActivationTokens);
        Assert.True(Assert.Single(board.Zones).Disabled);
        Assert.True(Assert.Single(board.Zones[0].Cards).Disabled);
    }
}

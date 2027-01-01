using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using PreparationGame = Tactable.Server.Tests.CampaignAgendaTests.PreparationGame;

namespace Tactable.Server.Tests;

public sealed class CampaignLoadoutTests
{
    [Theory]
    [InlineData("save")]
    [InlineData("clear")]
    [InlineData("expire")]
    [InlineData("hero")]
    public async Task UnsavedLoadoutPausesOnlyTheOfficerUntilReleased(string release)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var campaign = await JoinHeroes(game);
        var itemId = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        using var forbidden = await Editing(game.OfficerHttp, true);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var announced = await Editing(game.HeroHttp, true);
        Assert.Equal(HttpStatusCode.NoContent, announced.StatusCode);
        var waiting = await game.Read(game.OfficerHttp);
        Assert.NotNull(waiting["loadoutEditingUntil"]);
        Assert.Equal(game.Version, (int)waiting["version"]!);
        Assert.Equal((string?)campaign["updatedAt"], (string?)waiting["updatedAt"]);
        using var blocked = await game.TryOpen(game.OfficerHttp, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("campaign_loadout_editing",
            (string?)(await blocked.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["code"]);

        if (release == "save")
        {
            using var invalid = await Save(game, new { leftBehindCardIds = new[] { "missing" } });
            Assert.False(invalid.IsSuccessStatusCode);
            Assert.NotNull((await game.Read(game.OfficerHttp))["loadoutEditingUntil"]);
            using var saved = await Save(game, new { leftBehindCardIds = new[] { itemId } });
            saved.EnsureSuccessStatusCode();
            game.Version++;
        }
        else if (release == "clear")
        {
            using var cleared = await Editing(game.HeroHttp, false);
            Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        }
        else if (release == "expire")
        {
            using var connection = app.Services.GetRequiredService<Database>().Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE campaigns SET document = json_set(document, '$.loadoutEditingUntil', $past) WHERE id = $id
                """;
            command.Parameters.AddWithValue("$past", DateTimeOffset.UtcNow.AddSeconds(-1).ToString("O"));
            command.Parameters.AddWithValue("$id", (string)campaign["id"]!);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        if (release != "hero")
            Assert.Null((await game.Read(game.OfficerHttp))["loadoutEditingUntil"]);
        await game.Open("first", release == "hero" ? game.HeroHttp : game.OfficerHttp);
        Assert.Null((await game.Read(game.OfficerHttp))["loadoutEditingUntil"]);

        Task<HttpResponseMessage> Editing(HttpClient client, bool editing) =>
            client.PutAsJsonAsync($"{game.Path}/preparation/loadout-editing", new { version = game.Version, editing }, game.Token);
    }

    [Fact]
    public async Task RequiredMissionItemStaysWithItsHeroAndCannotBeSoldOrLeftBehind()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            Card(package, "hero-start")["preparation"]!["requiredForMission"] = true;
        });
        var campaign = await JoinHeroes(game);
        var itemId = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var missionItem = Assert.Single(campaign["preparation"]!["loadout"]!["items"]!.AsArray(),
            item => (string?)item!["ownedCardId"] == itemId)!;
        Assert.True((bool)missionItem["requiredForMission"]!);
        Assert.False((bool)missionItem["transferable"]!);

        using var transfer = await Save(game,
            new { transfers = new[] { new { ownedCardId = itemId, heroId = "guide" } } });
        Assert.Equal(HttpStatusCode.BadRequest, transfer.StatusCode);
        Assert.Equal("任务必带物品不能转交",
            (string?)(await transfer.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]);

        using var leaveBehind = await Save(game, new { leftBehindCardIds = new[] { itemId } });
        Assert.Equal(HttpStatusCode.BadRequest, leaveBehind.StatusCode);
        Assert.Equal("任务必带物品不能留在存档",
            (string?)(await leaveBehind.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]);

        using var saved = await Save(game, new { });
        saved.EnsureSuccessStatusCode();
        game.Version++;
        var roomId = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(roomId, "运输队", game.Token);
        Assert.Contains(table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards,
            card => card.OwnedCardId == itemId);

        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(roomId, "守卫", game.Token);
        var settled = await game.Settle(officer);
        game.Version = settled.CampaignVersion!.Value;
        using var sale = await game.HeroHttp.PostAsJsonAsync($"{game.Path}/preparation/sell",
            new { version = game.Version, ownedCardId = itemId }, game.Token);
        Assert.Equal(HttpStatusCode.Conflict, sale.StatusCode);
        Assert.Equal("任务必带物品不能出售",
            (string?)(await sale.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]);
    }

    [Fact]
    public async Task TransfersAtBranchRoomOpeningAndLeavesUncarriedItemInCampaign()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            Card(package, "hero-start")["itemCategory"] = "armor";
            Card(package, "reward")["itemCategory"] = "armor";
            Card(package, "hero-start")["preparation"]!["heroMods"] = new JsonObject { ["health"] = 3 };
            var guide = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            guide["health"] = 8;
            var book = package["storybooks"]![0]!;
            book["missions"]![0]!["kind"] = "story";
            var steps = book["flow"]!["steps"]!;
            steps[0] = JsonNode.Parse("""
                {"id":"opening","kind":"choice","chooseBy":"p2","missionIds":["first"],"next":"last"}
                """);
        });
        var current = await JoinHeroes(game);
        var item = Owned(current, "hero-start", "scout");
        var id = (string)item["id"]!;
        var reward = (string)Owned(current, "reward", "guide")["id"]!;

        using var denied = await Save(game, new { transfers = new[] { new { ownedCardId = id, heroId = "guide" } } }, game.OfficerHttp);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var saved = await Save(game, new
        {
            transfers = new[] { new { ownedCardId = id, heroId = "guide" } },
            leftBehindCardIds = new[] { id }
        });
        saved.EnsureSuccessStatusCode();
        current = (await saved.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal(++game.Version, (int)current["version"]!);
        Assert.Equal(id, (string?)Owned(current, "hero-start", "scout")["id"]);
        Assert.Equal(id, (string?)current["preparation"]!["loadout"]!["plan"]!["leftBehindCardIds"]![0]);
        Assert.False((bool)Assert.Single(current["preparation"]!["loadout"]!["items"]!.AsArray(),
            entry => (string?)entry!["ownedCardId"] == reward)!["transferable"]!);
        Assert.Null((await game.Read(game.OfficerHttp))["preparation"]!["loadout"]);
        Assert.DoesNotContain(CampaignPreparationTests.CardMoves(current), move => (string?)move["event"] == "transfer");

        var choice = current["story"]!["choice"]!;
        using var opened = await game.HeroHttp.PostAsJsonAsync($"{game.Path}/story/choice",
            new { version = game.Version, choiceId = (string)choice["id"]!, optionId = "mission:first" }, game.Token);
        Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync(game.Token));
        var roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["roomId"]!;
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(roomId, "巡线队", game.Token);
        Assert.DoesNotContain(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == id);
        Assert.Contains(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == reward);
        Assert.Null(Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1").Health);
        current = await game.Read(game.HeroHttp);
        Assert.Null(current["preparation"]!["loadout"]);
        Assert.Equal(id, (string?)Owned(current, "hero-start", "guide")["id"]);
        foreach (var view in new[] { current, await game.Read(game.OfficerHttp) })
        {
            var transfer = Assert.Single(CampaignPreparationTests.CardMoves(view), move => (string?)move["event"] == "transfer");
            Assert.Equal("hero-start", (string?)transfer["cardId"]);
            Assert.Equal("guide", (string?)transfer["groupId"]);
            Assert.Equal("owned", (string?)transfer["fromZoneId"]);
            Assert.Equal("owned", (string?)transfer["toZoneId"]);
        }

        using var archived = await game.HeroHttp.PostAsync($"/api/rooms/{roomId}/archive", null, game.Token);
        archived.EnsureSuccessStatusCode();
        current = await game.Read(game.HeroHttp);
        var loadout = current["preparation"]!["loadout"]!;
        Assert.Null(loadout["plan"]);
        Assert.Equal(id, (string?)Assert.Single(loadout["lastLeftBehindCardIds"]!.AsArray()));
        Assert.Null((await game.Read(game.OfficerHttp))["preparation"]!["loadout"]);
        game.Version = (int)current["version"]!;
        using var blocked = await game.TryOpen(game.HeroHttp, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        current = await game.Read(game.HeroHttp);
        Assert.Equal(id, (string?)Assert.Single(current["preparation"]!["loadout"]!["lastLeftBehindCardIds"]!.AsArray()));
        using var ready = await Save(game, new { leftBehindCardIds = new[] { reward } });
        ready.EnsureSuccessStatusCode();
        game.Version++;
        var reopened = await game.Open("first", game.HeroHttp);
        await using var returningHero = new TableSession(app, game.HeroId);
        table = await returningHero.Connect(reopened, "巡线队", game.Token);
        Assert.Contains(table.Zones.Single(zone => zone.Id == "p2-hero-guide").Cards, card => card.OwnedCardId == id);
        Assert.DoesNotContain(table.Zones.SelectMany(zone => zone.Cards), card => card.OwnedCardId == reward);
        Assert.Equal(11, Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1").Health);

        using var secondArchive = await game.HeroHttp.PostAsync($"/api/rooms/{reopened}/archive", null, game.Token);
        secondArchive.EnsureSuccessStatusCode();
        current = await game.Read(game.HeroHttp);
        Assert.Equal(reward, (string?)Assert.Single(current["preparation"]!["loadout"]!["lastLeftBehindCardIds"]!.AsArray()));
    }

    [Theory]
    [InlineData("armor", "护甲", 1)]
    [InlineData("weapon", "武器", 2)]
    [InlineData("equipment", "装备", 3)]
    public async Task CannotSaveOrOpenWithTooManyItems(string category, string label, int limit)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => Card(package, "shop-item")["itemCategory"] = category);
        await JoinHeroes(game);
        await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记库房物品",
            addCards = Enumerable.Repeat(new { cardDefId = "shop-item", heroId = "scout" }, limit + 1).ToArray()
        });

        using var rejected = await Save(game, new { });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        using var blocked = await game.TryOpen(game.OfficerHttp, "first");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        foreach (var response in new[] { rejected, blocked })
        {
            var error = (string)(await response.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]!;
            Assert.Contains($"「巡线员」本关最多携带 {limit} 件{label}", error);
        }
        var current = await game.Read(game.HeroHttp);
        Assert.Equal(game.Version, (int)current["version"]!);
        Assert.Null(current["activeRoomId"]);
    }

    [Fact]
    public async Task EnforcesSharedLimitGroupAcrossDifferentItemDefinitions()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            Card(package, "hero-start")["itemCategory"] = "armor";
            Card(package, "hero-start")["itemLimitGroup"] = "headgear";
            Card(package, "shop-item")["itemCategory"] = "equipment";
            Card(package, "shop-item")["itemLimitGroup"] = "headgear";
        });
        var campaign = await JoinHeroes(game);
        var startingItemId = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        campaign = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记库房物品",
            addCards = new[] { new { cardDefId = "shop-item", heroId = "scout" } }
        });
        var shopItemId = (string)Owned(campaign, "shop-item", "scout")["id"]!;
        var loadoutItems = campaign["preparation"]!["loadout"]!["items"]!.AsArray();
        Assert.Equal("headgear", (string?)Assert.Single(loadoutItems,
            item => (string?)item!["ownedCardId"] == startingItemId)!["itemLimitGroup"]);

        using var rejected = await Save(game, new { });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Contains("同一物品限制组最多携带 1 件",
            (string)(await rejected.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]!);

        using var accepted = await Save(game, new { leftBehindCardIds = new[] { startingItemId } });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var saved = (await accepted.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        Assert.Equal(shopItemId, (string?)Owned(saved, "shop-item", "scout")["id"]);
    }

    [Fact]
    public async Task RejectsTransferOfStartingRewardEvenWhenItHasAnItemCategory()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package => Card(package, "reward")["itemCategory"] = "equipment");
        var campaign = await JoinHeroes(game);
        var rewardId = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var rejected = await Save(game,
            new { transfers = new[] { new { ownedCardId = rewardId, heroId = "guide" } } });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("奖励牌不能转交", (string?)(await rejected.Content.ReadFromJsonAsync<JsonObject>(game.Token))!["error"]);
    }

    [Fact]
    public async Task SkipsTransfersAndKeepsUnclassifiedItemsInPlay()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup();
        var campaign = await JoinHeroes(game);
        var id = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        campaign = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记库房物品",
            addCards = Enumerable.Repeat(new { cardDefId = "shop-item", heroId = "scout" }, 4).ToArray()
        });
        var legacyItem = Assert.Single(campaign["preparation"]!["loadout"]!["items"]!.AsArray(),
            entry => (string?)entry!["ownedCardId"] == id)!;
        Assert.True((bool)legacyItem["transferable"]!);
        Assert.Null(legacyItem["itemCategory"]);
        using var draft = await Save(game, new { transfers = new[] { new { ownedCardId = id, heroId = "guide" } } });
        draft.EnsureSuccessStatusCode();
        game.Version++;
        using var skipped = await Save(game, new { });
        skipped.EnsureSuccessStatusCode();
        game.Version++;

        var roomId = await game.Open("first");
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(roomId, "巡线队", game.Token);
        var cards = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards;
        Assert.Contains(cards, card => card.OwnedCardId == id);
        Assert.Equal(4, cards.Count(card => card.DefId == "shop-item"));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ManualAttackMeasuresWithAvailableWeapons(int weaponCount, bool legacyRanged)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var unit = package["units"]!.AsArray().Single(row => (string?)row!["id"] == "p2-unit-3")!;
            unit["attack"]!["type"] = "melee";
        });
        var campaign = await JoinHeroes(game);
        if (weaponCount != 1)
        {
            var transfer = weaponCount == 0
                ? new { ownedCardId = (string)Owned(campaign, "hero-start", "scout")["id"]!, heroId = "guide" }
                : new { ownedCardId = (string)Owned(campaign, "guide-start", "guide")["id"]!, heroId = "scout" };
            using var saved = await Save(game, new { transfers = new[] { transfer } });
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
            game.Version++;
        }
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        var scout = table.Figures.Single(figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        var cards = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards;
        var roll = new JsonObject
        {
            ["type"] = "attack.roll", ["attackerFigureId"] = scout.Id, ["targetFigureId"] = guard.Id,
            ["attackDice"] = new JsonArray("strike"), ["defenseDice"] = new JsonArray("guard")
        };
        var legacy = await hero.Apply(roll, game.Token);
        Assert.Equal(legacyRanged, legacy.Rolls[^1].Measure!.Ranged);
        var rifleId = weaponCount == 0 ? null : cards.Single(card => card.DefId == "hero-start").Id;
        Assert.Equal(weaponCount == 1 ? rifleId : null, legacy.Rolls[^1].WeaponCardId);
        var beforeRestart = legacy;
        if (rifleId is not null)
        {
            roll["weaponCardId"] = rifleId;
            var chosen = await hero.Apply(roll, game.Token);
            Assert.Equal(rifleId, chosen.Rolls[^1].WeaponCardId);
            Assert.True(chosen.Rolls[^1].Measure!.Ranged);
            Assert.Equal("strike", chosen.Rolls[^1].Dice[0].DieId);
            beforeRestart = chosen;
        }
        roll["weaponCardId"] = cards.Single(card => card.DefId == "reward").Id;
        var rejected = await hero.Do(roll, game.Token);
        Assert.False(rejected.Ok);
        Assert.Equal("这件武器不可用于本次攻击", rejected.Error);

        await using var restarted = new TactableApp(app.DataPath);
        await using var returning = new TableSession(restarted, game.HeroId);
        var restored = await returning.Connect(room, "巡线队", game.Token);
        Assert.Equal(beforeRestart.Rolls.Select(r => (r.Id, r.WeaponCardId)),
            restored.Rolls.Select(r => (r.Id, r.WeaponCardId)));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, true)]
    public async Task SelectedWeaponControlsDiceSurgesAndCardEffects(bool chooseRifle, bool insertedAttack, bool retypeWeapon,
        bool sameDie = false)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package, insertedAttack, insertedAttackType: retypeWeapon ? "ranged" : null);
            if (sameDie)
                Card(package, "guide-start")["weapon"]!["attack"]!["dice"]![0] = "aim";
            if (retypeWeapon)
            {
                var effect = package["effects"]!.AsArray().Single(row => (string?)row!["id"] == "guide-start-attack")!;
                effect["conditions"] = JsonNode.Parse("""
                    {"type":"all","all":[
                      {"type":"compare","ref":"attack.printedWeaponType","operator":"eq","value":"melee"},
                      {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"ranged"}]}
                    """);
            }
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var staff = (string)Owned(campaign, "guide-start", "guide")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        var otherSight = (string)Owned(campaign, "reward", "guide")["id"]!;
        var transfers = new[] { new { ownedCardId = staff, heroId = "scout" } };

        using var otherHero = await Save(game, new
        {
            transfers, weaponAttachments = new[] { new { modificationOwnedCardId = otherSight, weaponOwnedCardId = rifle } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, otherHero.StatusCode);
        using var incompatible = await Save(game, new
        {
            transfers, weaponAttachments = new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = staff } }
        });
        Assert.Equal(HttpStatusCode.Conflict, incompatible.StatusCode);
        using var saved = await Save(game, new
        {
            transfers, weaponAttachments = new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle } }
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        var persisted = await game.Read(game.HeroHttp);
        Assert.Equal(rifle, (string?)Owned(persisted, "reward", "scout")["attachedToOwnedCardId"]);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var cards = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards;
        var rifleCard = Assert.Single(cards, card => card.OwnedCardId == rifle);
        var staffCard = Assert.Single(cards, card => card.OwnedCardId == staff);
        Assert.Equal(rifle, Assert.Single(cards, card => card.OwnedCardId == sight).AttachedToOwnedCardId);

        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);

        if (insertedAttack)
        {
            Assert.Equal("action.inserted", table.Action.Choice?.Kind);
            Assert.Contains("attack", table.Action.Choice!.Options!.Select(option => option.Id));
            table = await hero.Apply(ResolveChoice(table, "attack"), game.Token);
            for (var step = 0; table.Action.Choice is { } choice && step < 8; step++)
            {
                var options = choice.Options!;
                var option = options.FirstOrDefault(item => item.Id is "finish" || item.Id == guard.Id)
                    ?? options.Last();
                table = await hero.Apply(ResolveChoice(table, option.Id), game.Token);
            }

            var inserted = Assert.Single(table.Rolls);
            Assert.True(inserted.Applied);
            Assert.Equal(staffCard.Id, inserted.WeaponCardId);
            Assert.Equal("strike", Assert.Single(inserted.Dice, die => die.Pool == "attack").DieId);
            Assert.Equal(retypeWeapon, inserted.Measure!.Ranged);
            Assert.Equal(4, inserted.Modifiers.Damage);
            Assert.Equal(2, table.Action.ActionsLeft);
            return;
        }

        var attack = Assert.Single(table.Action.Available, option => option.Type == "attack");
        Assert.Equal(2, attack.Weapons!.Length);
        Assert.All(attack.Weapons, option => Assert.Contains(guard.Id, option.TargetIds));
        var target = new { kind = "figure", id = guard.Id };
        foreach (var weaponCardId in new[] { rifleCard.Id, staffCard.Id })
        {
            var preview = await hero.Invoke<AttackPreview>("QueryAttackPreview",
                [new { attackerFigureId = scout.Id, target, weaponCardId }], game.Token);
            Assert.True(preview.CanSubmit, preview.Reason);
            Assert.Equal(weaponCardId, preview.Weapon.CardId);
            Assert.NotNull(preview.Odds);
        }
        var rejected = await hero.Do(new
        {
            type = "attack.declare", attackerFigureId = scout.Id, target, weaponCardId = "wrong-card"
        }, game.Token);
        Assert.False(rejected.Ok);

        if (chooseRifle)
        {
            table = await hero.Apply(new { type = "attack.declare", attackerFigureId = scout.Id, target }, game.Token);
            Assert.Equal("attack.weapon", table.Action.Choice?.Kind);
            Assert.Equal(new[] { rifleCard.Id, staffCard.Id }.Order(),
                table.Action.Choice!.Options!.Select(option => option.Id).Order());
            table = await Resolve(table, rifleCard.Id);
        }
        else
            table = await hero.Apply(new
            {
                type = "attack.declare", attackerFigureId = scout.Id, target, weaponCardId = staffCard.Id
            }, game.Token);

        Assert.Equal("surge", table.Action.Choice?.Kind);
        Assert.Contains(table.Action.Choice!.Options!, option =>
            option.Label.Contains(chooseRifle ? "定点射击" : "精准挥击"));
        var roll = Assert.Single(table.Rolls);
        Assert.Equal(chooseRifle ? rifleCard.Id : staffCard.Id, roll.WeaponCardId);
        Assert.Equal(chooseRifle ? "aim" : "strike", Assert.Single(roll.Dice, die => die.Pool == "attack").DieId);
        Assert.Equal(chooseRifle ? 3 : 4, roll.Modifiers.Damage);
        if (sameDie)
        {
            await hero.Apply(new { type = "undo" }, game.Token);
            var switched = await hero.Apply(new
            {
                type = "attack.declare", attackerFigureId = scout.Id, target, weaponCardId = staffCard.Id
            }, game.Token);
            var other = Assert.Single(switched.Rolls);
            Assert.Equal(staffCard.Id, other.WeaponCardId);
            Assert.Equal(roll.Dice, other.Dice);
            return;
        }
        table = await Resolve(table, "finish");
        Assert.True(Assert.Single(table.Rolls).Applied);
        Assert.Equal(1, table.Action.ActionsLeft);

        Task<TableView> Resolve(TableView current, string optionId) => hero.Apply(new
        {
            type = "choice.resolve", choiceId = current.Action.Choice!.Id, optionId, current.Seq, requestId = Guid.NewGuid()
        }, game.Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefenderChoosesAdjacentProtectorAndUsesGroupMarkers(bool protect)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var units = package["units"]!.AsArray();
            units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!["figures"] = 1;
            units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!["defense"] = new JsonArray("guard");
            units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!["attack"] =
                JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
            var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "guard")!;
            foreach (var face in die["faces"]!.AsArray())
                face!["block"] = 1;
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"protect","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"triggered","timing":["attack.declare","attack.after"],
                 "conditions":{"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.figure"}},
                 "operations":[
                   {"type":"if","condition":{"type":"compare","ref":"window.timing","operator":"eq","value":"attack.declare"},
                    "then":[
                      {"type":"changeMarker","markerId":"charge","delta":1,
                       "target":{"kind":"context","objectKind":"deploymentGroup","selector":"attack.attacker.groupId"}},
                      {"type":"choose","choiceId":"protector","required":false,"prompt":"选择保护者",
                       "source":{"kind":"adjacent","objectKind":"hero","anchor":"attack.target","healthyOnly":true}},
                      {"type":"if","condition":{"type":"hasTargets","target":{"kind":"context","selector":"choice.protector"}},
                       "then":[{"type":"addDie","pool":"defense","die":"guard","count":1}]}],
                    "else":[
                      {"type":"changeMarker","markerId":"signal","delta":1,
                       "target":{"kind":"context","objectKind":"deploymentGroup","selector":"attack.target.groupId"}},
                      {"type":"damage","amount":{"ref":"attack.block"},"target":{"kind":"context","selector":"choice.protector"}}]}]}
                """));
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var initial = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var scout = initial.Figures.Single(figure => figure.UnitDefId == "p2-unit-3");
        var ally = initial.Figures.Single(figure => figure.UnitDefId == "p2-unit-1");
        var guard = initial.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await hero.Apply(new { type = "figure.move", figureId = ally.Id, x = 4, y = 5, reason = "布置向导" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫先行动" }, game.Token);
        await officer.Apply(new { type = "activation.start", groupId = guard.GroupId }, game.Token);
        var declared = await officer.Apply(new
        {
            type = "attack.declare", attackerFigureId = guard.Id, target = new { kind = "figure", id = scout.Id }
        }, game.Token);
        var table = await hero.View(view => view.Seq == declared.Seq, game.Token);
        Assert.Contains(table.Action.Choice!.Options!, item => item.Id == ally.Id);
        table = await hero.Apply(ResolveChoice(table, protect ? ally.Id : "@skip"), game.Token);
        // 攻方仍在行动，但 0 伤害、1 电打不穿任一组格挡。保护者的后置效果仍须结算。
        Assert.Null(table.Action.Choice);
        var roll = Assert.Single(table.Rolls);
        Assert.Contains("剩 1 电，花了也不改变结果", roll.AttackDetails!);
        Assert.True(roll.Applied);
        Assert.Equal(protect ? 2 : 1, roll.Tally.Block);
        Assert.Equal(protect ? 2 : 0, table.Figures.Single(item => item.Id == ally.Id).Damage);
        Assert.Equal("charge", Assert.Single(table.Groups.Single(group => group.Id == guard.GroupId).Markers!).Id);
        Assert.Equal("signal", Assert.Single(table.Groups.Single(group => group.Id == scout.GroupId).Markers!).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BorrowedWeaponRequiresCarriedInstanceAndRetainsItAcrossTwoTargets(bool armed)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!["figures"] = 1;
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"practice","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                 "mode":"triggered","timing":["activation.start"],"operations":[
                   {"type":"choose","choiceId":"holder","required":true,"prompt":"选择武器持有者",
                    "source":{"kind":"adjacent","objectKind":"hero","anchor":"source.figure","relation":"enemy"}},
                   {"type":"extraAttack","attacker":{"kind":"self"},"weaponOf":"choice.holder","storeAs":"first"},
                   {"type":"extraAttack","attacker":{"kind":"self"},"weaponOf":"choice.holder","weapon":"first.weaponCardId"}]}
                """));
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var staff = (string)Owned(campaign, "guide-start", "guide")["id"]!;
        using var saved = await Save(game, new { transfers = new[] { new { ownedCardId = staff, heroId = "scout" } } });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        game.Version++;
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var initial = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var weapon = initial.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards.Single(card => card.OwnedCardId == rifle);
        var scout = initial.Figures.Single(figure => figure.UnitDefId == "p2-unit-3");
        var ally = initial.Figures.Single(figure => figure.UnitDefId == "p2-unit-1");
        var guard = initial.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await hero.Apply(new { type = "figure.move", figureId = ally.Id, x = 4, y = 5, reason = "布置向导" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫先行动" }, game.Token);
        var table = await officer.Apply(new { type = "activation.start", groupId = guard.GroupId }, game.Token);
        table = await officer.Apply(ResolveChoice(table, armed ? scout.Id : ally.Id), game.Token);
        if (!armed)
        {
            Assert.Null(table.Action.Choice);
            Assert.Empty(table.Rolls);
            return;
        }
        Assert.Equal("attack.weapon", table.Action.Choice?.Kind);
        table = await officer.Apply(ResolveChoice(table, weapon.Id), game.Token);
        foreach (var (target, cell) in new[] { (scout, "（第 5 行第 6 列）"), (ally, "（第 6 行第 5 列）") })
        {
            Assert.Equal("attack.target", table.Action.Choice?.Kind);
            var option = Assert.Single(table.Action.Choice!.Options!, item => item.Label.EndsWith(cell));
            table = await officer.Apply(ResolveChoice(table, option.Id), game.Token);
            Assert.Contains(table.Rolls, roll => roll.Target?.Id == target.Id);
            Assert.Equal("surge", table.Action.Choice?.Kind);
            Assert.Contains(table.Action.Choice!.Options!, option => option.Label.Contains("定点射击"));
            table = await officer.Apply(ResolveChoice(table, "finish"), game.Token);
        }
        Assert.Equal(2, table.Rolls.Count);
        Assert.All(table.Rolls, roll =>
        {
            Assert.True(roll.Applied);
            Assert.Equal(weapon.Id, roll.WeaponCardId);
            Assert.Equal("aim", Assert.Single(roll.Dice, die => die.Pool == "attack").DieId);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedAttackReusesWeaponAndLetsAttackerRemoveOneDie(bool addDice)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package, addNestedAttack: true);
            if (addDice)
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"weapon-add-die","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                     "mode":"triggered","timing":["attack.dicePool"],
                     "operations":[{"type":"addDie","pool":"attack","die":"strike","count":1}]}
                    """));
            else
                package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["defense"] = new JsonArray();
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var saved = await Save(game, new
        {
            weaponAttachments = new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle } }
        });
        saved.EnsureSuccessStatusCode();
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        var rifleCardId = table.Zones.SelectMany(zone => zone.Cards)
            .Single(card => card.OwnedCardId == rifle).Id;
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        table = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = scout.Id,
            target = new { kind = "figure", id = guard.Id }
        }, game.Token);
        if (table.Action.Choice?.Kind == "attack.weapon")
            table = await hero.Apply(ResolveChoice(table, rifleCardId), game.Token);

        var choseDie = false;
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            if (choice.Prompt == "移除哪颗攻击骰？")
            {
                Assert.False(choseDie);
                Assert.Single(table.Rolls);
                Assert.Equal(addDice ? new[] { "0", "1" } : ["0"], choice.Options!.Select(item => item.Id));
                choseDie = true;
                table = await hero.Apply(ResolveChoice(table, "0"), game.Token);
                continue;
            }
            var option = choice.Options!.FirstOrDefault(item => item.Id == "finish")
                ?? choice.Options!.FirstOrDefault(item => item.Id == guard.Id)
                ?? choice.Options!.First();
            table = await hero.Apply(ResolveChoice(table, option.Id), game.Token);
        }

        Assert.Null(table.Action.Choice);
        Assert.True(choseDie);
        Assert.Equal(2, table.Rolls.Count);
        Assert.All(table.Rolls, roll =>
        {
            Assert.Equal(rifleCardId, roll.WeaponCardId);
            Assert.Equal(guard.Id, roll.TargetFigureId);
            Assert.True(roll.Modifiers.Damage >= 2);
            Assert.True(roll.Applied);
        });
        Assert.Equal(addDice ? new[] { "aim", "strike", "guard" } : ["aim"], table.Rolls[0].Dice.Select(die => die.DieId));
        Assert.Equal(addDice ? new[] { "strike", "guard" } : [], table.Rolls[1].Dice.Select(die => die.DieId));

        object ResolveChoice(TableView current, string optionId) => new
        {
            type = "choice.resolve", choiceId = current.Action.Choice!.Id, optionId,
            current.Seq, requestId = Guid.NewGuid()
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FaceUpAttachmentAffectsBothRollEstimatesWithoutItsPrivateName(bool minimum)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            var attacker = units.Single(u => (string?)u!["id"] == "p2-unit-3")!;
            attacker["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"],"rerolls":1}""");
            attacker["surges"] = new JsonArray();
            var guard = units.Single(u => (string?)u!["id"] == "p1-unit-1")!;
            guard["figures"] = 1;
            guard["health"] = 10;
            guard["defense"] = new JsonArray("guard");
            var dice = package["dice"]!.AsArray();
            foreach (var die in dice.Where(d => (string?)d!["id"] is "strike" or "guard"))
                die!["faces"] = new JsonArray(Enumerable.Range(0, 6).Select(_ =>
                    (string?)die!["id"] == "strike" ? JsonNode.Parse("""{"damage":3}""") : JsonNode.Parse("""{"evade":1}""")).ToArray());
            package["scenarios"]![0]!["script"]!["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"}]
                """);
            var effects = JsonNode.Parse("""
                [{"id":"attach","schemaVersion":1,"source":{"kind":"card","ref":"class-start","groupAttachment":"available"},
                  "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup"}]},
                 {"id":"shield","schemaVersion":1,"source":{"kind":"card","ref":"class-start","groupAttachment":"attached"},
                  "mode":"passive","visibility":"owner","timing":["attack.beforeSurges"],
                  "conditions":{"type":"all","all":[
                    {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"attack.target"}},
                    {"type":"compare","ref":"attack.defenseDie.guard.evade","operator":"gt","value":0}]},
                  "operations":[{"type":"modifyRoll","field":"block","delta":2,"roll":"current"}]}]
                """)!;
            if (minimum)
            {
                var limit = effects[1]!;
                limit["mode"] = "triggered";
                limit["timing"]![0] = "attack.resolve";
                limit["conditions"]!["all"]![1] = JsonNode.Parse("""
                    {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"melee"}
                    """);
                limit["operations"]![0] = JsonNode.Parse("""{"type":"requireAttackAccuracy","amount":1}""");
            }
            package["effects"] = effects;
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "指挥员", token);
        var target = Assert.Single(initial.Figures, f => f.Owner == "p1");
        var equipped = await officer.Apply(ResolveChoice(initial, target.GroupId), token);
        Assert.Contains(equipped.Zones.SelectMany(z => z.Cards), c => c.FaceUp && c.AttachedToGroupId == target.GroupId);
        var joined = await hero.Join(room, "运输队", "p2", token);
        var scout = Assert.Single(joined.Figures, f => f.UnitDefId == "p2-unit-3");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 2, y = 1, reason = "布置棋子" }, token);
        await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        var offered = await hero.Apply(new { type = "attack.declare", attackerFigureId = scout.Id,
            target = new { kind = "figure", id = target.Id } }, token);
        Assert.Equal("attack.reroll", offered.Action.Choice?.Kind);
        var other = await officer.View(v => v.Seq == offered.Seq && v.Rolls.Count == 1, token);
        var roll = Assert.Single(offered.Rolls);
        var estimate = Assert.IsType<AttackTally>(roll.Estimate);
        Assert.Equal(estimate, Assert.Single(other.Rolls).Estimate);
        Assert.Equal(minimum ? 1 : (int?)null, roll.Steps!.Accuracy.Need);
        Assert.Equal(!minimum, estimate.Hit);
        Assert.Equal(minimum ? 0 : 2, estimate.Block);
        Assert.Equal(minimum ? 0 : 1, estimate.NetDamage);
        if (!minimum)
            Assert.Contains(roll.Steps.Modifiers, m => m.Field == "block" && m.Amount == 2 && m.Source is null);
        var final = await hero.Apply(ResolveChoice(offered, "finish"), token);
        Assert.Equal(estimate, Assert.Single(final.Rolls).Tally);
    }

    [Theory]
    [InlineData("verified")]
    [InlineData("missingHolder")]
    [InlineData("missingHistory")]
    public async Task LegacyRerollVerifiesAttachedSupportForBothSeatsOrOmitsTheEstimate(string evidence)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        var token = game.Token;
        await game.Setup(configure: package =>
        {
            var units = package["units"]!.AsArray();
            units.Single(u => (string?)u!["id"] == "p1-unit-1")!["figures"] = 1;
            var shooter = units.Single(u => (string?)u!["id"] == "p1-unit-2")!;
            shooter["figures"] = 1;
            shooter["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":1}""");
            shooter["surges"] = new JsonArray();
            units.Single(u => (string?)u!["id"] == "p2-unit-3")!["defense"] = new JsonArray();
            package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "strike")!["faces"] =
                new JsonArray(Enumerable.Range(0, 6).Select(_ => JsonNode.Parse("""{"accuracy":3,"damage":2}""")).ToArray());
            var script = package["scenarios"]![0]!["script"]!;
            script["regions"]!.AsArray().Add(JsonNode.Parse("""{"id":"post","name":"岗哨","cells":[[1,0]]}"""));
            script["setup"]!["groups"] = JsonNode.Parse("""
                [{"ref":"guard","unitDefId":"p1-unit-1","seat":"p1","regionId":"depot"},
                 {"ref":"shooter","unitDefId":"p1-unit-2","seat":"p1","regionId":"post"}]
                """);
            package["effects"] = JsonNode.Parse("""
                [{"id":"attach","schemaVersion":1,"source":{"kind":"card","ref":"class-start","groupAttachment":"available"},
                  "mode":"triggered","timing":["deploy.after"],"operations":[{"type":"attachToGroup"}]},
                 {"id":"assist","schemaVersion":1,"source":{"kind":"card","ref":"class-start","groupAttachment":"attached",
                    "attackScope":{"kind":"adjacent","relation":"ally","objectKind":"figure"}},
                  "mode":"passive","visibility":"owner","timing":["attack.declare"],
                  "operations":[{"type":"modifyRoll","field":"accuracy","delta":2,"roll":"attack"},
                                {"type":"modifyRoll","field":"damage","delta":1,"roll":"attack"}]}]
                """);
        });
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await using var hero = new TableSession(app, game.HeroId);
        var initial = await officer.Connect(room, "指挥员", token);
        var support = Assert.Single(initial.Figures, f => f.UnitDefId == "p1-unit-1");
        var equipped = await officer.Apply(ResolveChoice(initial, support.GroupId), token);
        Assert.Contains(equipped.Zones.SelectMany(z => z.Cards), c => c.FaceUp && c.AttachedToGroupId == support.GroupId);
        var attacker = Assert.Single(equipped.Figures, f => f.UnitDefId == "p1-unit-2");
        var joined = await hero.Join(room, "运输队", "p2", token);
        var target = Assert.Single(joined.Figures, f => f.UnitDefId == "p2-unit-3");
        await hero.Apply(new { type = "figure.move", figureId = target.Id, x = 5, y = 0, reason = "布置棋子" }, token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "守卫先行动" }, token);
        await officer.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var offered = await officer.Apply(new { type = "attack.declare", attackerFigureId = attacker.Id,
            target = new { kind = "figure", id = target.Id } }, token);
        Assert.Equal("attack.reroll", offered.Action.Choice?.Kind);
        var expected = Assert.IsType<AttackTally>(Assert.Single(offered.Rolls).Estimate);
        Assert.Equal((5, 3, true), (expected.Accuracy, expected.Damage, expected.Hit));

        // 只从真实重掷待选的序列化副本删去旧档没有的字段。正式结算仍走原房间。
        var saved = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive(), r => r.RoomId == room);
        var raw = Assert.Single(saved.Board.Rolls);
        var data = JsonSerializer.SerializeToNode(saved.PendingBatch, Database.Json)!;
        var modifiers = data["effectOutputs"]!.AsArray().Where(o => (string?)o!["type"] == "modifyRoll").ToArray();
        Assert.Equal(2, modifiers.Length);
        foreach (var modifier in modifiers)
            Assert.True(modifier!.AsObject().Remove("publicRollValue"));

        // 只缺一项的持牌棋子，或没有当次实例记录，即使场上有同名明牌也要放弃整份预计。
        if (evidence == "missingHolder")
            Assert.True(modifiers[1]!["source"]!.AsObject().Remove("figureId"));
        if (evidence == "missingHistory")
            Assert.True(data.AsObject().Remove("scheduled"));
        var legacy = saved with { PendingBatch = data.Deserialize<RuleBatch>(Database.Json) };
        foreach (var player in new[] { game.OfficerId, game.HeroId })
        {
            var roll = Assert.Single(legacy.View(Guid.Parse(player), []).Rolls);
            if (evidence != "verified")
            {
                Assert.Null(roll.Estimate);
                Assert.Equal(raw.Steps!.Modifiers, roll.Steps!.Modifiers);
                Assert.Equal(raw.Dice, roll.Dice);
                continue;
            }
            Assert.Equal(3, roll.Steps!.Accuracy.Dice);
            Assert.Equal(4, roll.Steps.Accuracy.Need);
            Assert.Equal(expected, roll.Estimate);
            Assert.Contains(roll.Steps.Modifiers, m => m.Field == "accuracy" && m.Amount == 2 && m.Source is null);
        }

        var final = await officer.Apply(ResolveChoice(offered, "finish"), token);
        Assert.Equal(expected, Assert.Single(final.Rolls).Tally);
    }

    [Theory]
    [InlineData("attack.declare")]
    [InlineData("attack.beforeSurges")]
    public async Task RangedModificationIsCountedBeforeWeaponReroll(string timing)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "hero-start")["weapon"]!["attack"]!["rerolls"] = 1;
            foreach (var face in package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "aim")!["faces"]!.AsArray())
                face!["accuracy"] = 2;
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"scope","schemaVersion":1,"source":{"kind":"card","ref":"reward"},
                 "mode":"passive","visibility":"owner","timing":["attack.beforeSurges"],
                 "operations":[{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":2}]}
                """));
            package["effects"]!.AsArray().Last()!["timing"]![0] = timing;
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var saved = await Save(game, new
        {
            weaponAttachments = new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle } }
        });
        saved.EnsureSuccessStatusCode();
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        var rifleCardId = table.Zones.SelectMany(zone => zone.Cards)
            .Single(card => card.OwnedCardId == rifle).Id;
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 2, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        table = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = scout.Id,
            target = new { kind = "figure", id = guard.Id }
        }, game.Token);
        if (table.Action.Choice?.Kind == "attack.weapon")
            table = await hero.Apply(ResolveChoice(table, rifleCardId), game.Token);

        var roll = Assert.Single(table.Rolls);
        Assert.Equal("attack.reroll", table.Action.Choice?.Kind);
        Assert.Equal(3, roll.Steps!.Accuracy.Need);
        Assert.Equal(2, roll.Steps.Accuracy.Dice);
        Assert.Equal(4, roll.Estimate!.Accuracy);
        Assert.True(roll.Estimate.Hit);
        var other = await officer.View(v => v.Seq == table.Seq && v.Rolls.Count == 1, game.Token);
        var defense = Assert.Single(other.Rolls);
        Assert.Equal(roll.Estimate, defense.Estimate);
        Assert.Equal(roll.Steps.Modifiers, defense.Steps!.Modifiers);
        Assert.Equal(3, roll.Estimate.Damage);
        Assert.Contains(roll.Steps!.Modifiers, m => m.Field == "accuracy" && m.Amount == 2 && m.Source is null);
        table = await hero.Apply(ResolveChoice(table, "finish"), game.Token);
        if (table.Action.Choice?.Kind == "surge")
            table = await hero.Apply(ResolveChoice(table, "finish"), game.Token);
        Assert.Equal(roll.Estimate, Assert.Single(table.Rolls).Tally);
    }

    [Theory]
    [InlineData(false, true, true, 0)]
    [InlineData(true, true, true, 1)]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, true, 0)]
    public async Task WeaponModificationUsesNativeReachForTargetingAndPierce(
        bool nativeReach, bool attached, bool canAttack, int pierce)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "hero-start")["weapon"]!["attack"] = new JsonObject
            {
                ["type"] = "melee", ["dice"] = new JsonArray("strike")
            };
            if (nativeReach)
                Card(package, "hero-start")["weapon"]!["attack"]!["reach"] = 2;
            Card(package, "reward")["modification"]!["weaponType"] = "melee";
            foreach (var effect in JsonNode.Parse("""
                [{"id":"practice-extension","schemaVersion":1,"source":{"kind":"card","ref":"reward"},
                  "mode":"passive","timing":["attack.targetCheck"],
                  "conditions":{"type":"compare","ref":"attack.weapon.baseReach","operator":"eq","value":1},
                  "operations":[{"type":"extendAttackReach","reach":2}]},
                 {"id":"practice-penetration","schemaVersion":1,"source":{"kind":"card","ref":"reward"},
                  "mode":"triggered","timing":["attack.resolve"],
                  "conditions":{"type":"compare","ref":"attack.weapon.baseReach","operator":"gte","value":2},
                  "operations":[{"type":"pierce","roll":"current","amount":1}]}]
                """)!.AsArray())
                package["effects"]!.AsArray().Add(effect!.DeepClone());
        });
        var campaign = await JoinHeroes(game);
        var weapon = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var otherWeapon = (string)Owned(campaign, "guide-start", "guide")["id"]!;
        var modification = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var saved = await Save(game, new
        {
            transfers = new[] { new { ownedCardId = otherWeapon, heroId = "scout" } },
            weaponAttachments = attached
                ? new[] { new { modificationOwnedCardId = modification, weaponOwnedCardId = weapon } } : []
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var cards = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards;
        var weaponId = Assert.Single(cards, card => card.OwnedCardId == weapon).Id;
        var otherWeaponId = Assert.Single(cards, card => card.OwnedCardId == otherWeapon).Id;
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 3, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);

        var weapons = table.Action.Available.SingleOrDefault(option => option.Type == "attack")?.Weapons ?? [];
        Assert.Equal(canAttack, weapons.Any(option => option.CardId == weaponId && option.TargetIds.Contains(guard.Id)));
        Assert.DoesNotContain(weapons, option => option.CardId == otherWeaponId && option.TargetIds.Contains(guard.Id));
        var attack = new { type = "attack.declare", attackerFigureId = scout.Id,
            target = new { kind = "figure", id = guard.Id }, weaponCardId = weaponId };
        if (!canAttack)
        {
            Assert.False((await hero.Do(attack, game.Token)).Ok);
            return;
        }

        table = await hero.Apply(attack, game.Token);
        Assert.Equal("surge", table.Action.Choice?.Kind);
        table = await hero.Apply(new { type = "choice.resolve", choiceId = table.Action.Choice!.Id,
            optionId = "finish", table.Seq, requestId = Guid.NewGuid() }, game.Token);
        var roll = Assert.Single(table.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(2, roll.Measure!.Distance);
        Assert.Equal(pierce, roll.Modifiers.Pierce);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task OnlyAnAttachedModificationGrantsTheHolderAnActionWithItsWeapon(bool attached, bool hasTarget)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            package["conditions"] = JsonNode.Parse("""[{"id":"focus","name":"专注","color":"#338844"}]""");
            var die = package["dice"]!.AsArray().First(item => (string?)item!["id"] == "aim")!.DeepClone();
            die["id"] = "green";
            package["dice"]!.AsArray().Add(die);
            package["effects"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"sight-action","schemaVersion":1,"source":{"kind":"card","ref":"reward"},
                 "mode":"activated","timing":["effect.activate"],
                 "cost":{"type":"action","amount":2,"countsAsAttack":true},
                 "operations":[{"type":"extraAttack","attacker":{"kind":"self"},
                  "weapon":"source.attachedWeapon","requireCandidate":true,"attackerCondition":"focus"}]}
                """));
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var staff = (string)Owned(campaign, "guide-start", "guide")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var saved = await Save(game, new
        {
            transfers = new[] { new { ownedCardId = staff, heroId = "scout" } },
            weaponAttachments = attached ? new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle } } : []
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var rifleCardId = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards
            .Single(card => card.OwnedCardId == rifle).Id;
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        if (hasTarget)
            await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        else
            foreach (var enemy in table.Figures.Where(figure => figure.Owner == "p1" && figure.X is not null))
                await officer.Apply(new { type = "figure.defeat", figureId = enemy.Id }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        if (!attached || !hasTarget)
        {
            Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
            Assert.Equal(2, table.Action.ActionsLeft);
            Assert.Empty(table.Figures.Single(figure => figure.Id == scout.Id).Conditions);
            return;
        }

        var action = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");
        table = await hero.Apply(new { type = "effect.activate", effectId = action.Id }, game.Token);
        while (table.Action.Choice is { } choice)
        {
            Assert.NotEqual("attack.weapon", choice.Kind);
            var option = choice.Options!.FirstOrDefault(item => item.Id == "finish")
                ?? choice.Options!.First(item => item.Id == guard.Id);
            table = await hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = option.Id, table.Seq, requestId = Guid.NewGuid()
            }, game.Token);
        }

        var roll = Assert.Single(table.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(rifleCardId, roll.WeaponCardId);
        Assert.Contains(roll.Dice, die => die.DieId == "green");
        Assert.Empty(table.Figures.Single(figure => figure.Id == scout.Id).Conditions);
        Assert.Equal(3, roll.Modifiers.Damage);
        Assert.Equal(0, table.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CardGrantsPaidDieReplacementToTheActualAttacker(bool useSetup, bool replaceDie)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
            var guide = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            guide["strain"] = 4;
            var effects = package["effects"]!.AsArray();
            foreach (var effect in JsonNode.Parse("""
                [
                  {"id":"grant-signal","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                   "mode":"triggered","timing":["activation.start"],
                   "operations":[{"type":"changeMarker","target":{"kind":"self"},"label":"信号标记","markerId":"signal","delta":1}]},
                  {"id":"signal-attack","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                   "mode":"triggered","timing":["attack.declare"],"completion":{},
                   "conditions":{"type":"compare","ref":"attack.attacker.owner","operator":"eq","value":{"ref":"source.seat"}},
                   "cost":{"type":"marker","amount":1,"optional":true,"marker":{"id":"signal","figure":"attack.attacker"}},
                   "operations":[{"type":"modifyRoll","roll":"attack","field":"surge","delta":1}]},
                  {"id":"record-signal","schemaVersion":1,"source":{"kind":"card","ref":"hero-advance"},
                   "mode":"triggered","timing":["effect.after"],
                   "conditions":{"type":"compare","ref":"effect.id","operator":"eq","value":"signal-attack"},
                   "operations":[{"type":"recordAttackFlag","key":"signal-used"}]},
                  {"id":"adjust-die","schemaVersion":1,"nameZh":"调整骰池",
                   "source":{"kind":"card","ref":"hero-advance",
                     "grantTo":{"kind":"context","selector":"attack.attacker"}},
                   "mode":"activated","timing":["attack.dicePool"],"cost":{"strain":1},
                   "conditions":{"type":"all","all":[
                     {"type":"compare","ref":"attack.flag.signal-used","operator":"eq","value":true},
                     {"type":"compare","ref":"attack.dicePool.attack","operator":"gt","value":0}]},
                   "operations":[{"type":"replaceDie","pool":"attack","chooseFrom":"required",
                     "chooseTo":true,"differentFrom":true}]}
                ]
                """)!.AsArray())
                effects.Add(effect!.DeepClone());
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guide = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-1");
        var guard = table.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = guide.Id, x = 5, y = 4, reason = "布置引路人" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        await hero.Apply(new { type = "activation.start", groupId = guide.GroupId }, game.Token);
        var attack = new
        {
            type = "attack.declare", attackerFigureId = guide.Id, target = new { kind = "figure", id = guard.Id }
        };

        table = await hero.Apply(attack, game.Token);
        Assert.Equal("effect", table.Action.Choice?.Kind);
        Assert.Equal("花 1 枚信号标记并使用", table.Action.Choice!.Options!.Single(option => option.Id == "pay").Label);
        table = await hero.Apply(ResolveChoice(table, useSetup ? "pay" : "@skip"), game.Token);
        if (useSetup)
        {
            Assert.Equal("effect", table.Action.Choice?.Kind);
            table = await hero.Apply(ResolveChoice(table, replaceDie ? "activate" : "@skip"), game.Token);
        }
        if (replaceDie)
        {
            Assert.Equal("strike", Assert.Single(table.Action.Choice!.Options!).Id);
            table = await hero.Apply(ResolveChoice(table, "strike"), game.Token);
            Assert.DoesNotContain(table.Action.Choice!.Options!, option => option.Id == "strike");
            Assert.Contains(table.Action.Choice.Options!, option => option.Id == "aim");
            table = await hero.Apply(ResolveChoice(table, "aim"), game.Token);
        }

        Assert.Equal("surge", table.Action.Choice?.Kind);
        table = await hero.Apply(ResolveChoice(table, "finish"), game.Token);
        Assert.Null(table.Action.Choice);
        var roll = Assert.Single(table.Rolls);
        Assert.Contains(roll.Dice, die => die.DieId == (replaceDie ? "aim" : "strike"));
        Assert.DoesNotContain(roll.Dice, die => die.DieId == (replaceDie ? "strike" : "aim"));
        Assert.Equal(replaceDie ? 1 : 0, table.Figures.Single(figure => figure.Id == guide.Id).Strain);
        Assert.Equal(0, table.Figures.Single(figure => figure.Id == scout.Id).Strain);

        if (useSetup)
        {
            // 下一击没有支付标记，前一次完成的效果不能再次开启换骰。
            table = await hero.Apply(attack, game.Token);
            Assert.Equal("surge", table.Action.Choice?.Kind);
            Assert.Contains(table.Rolls.Last().Dice, die => die.DieId == "strike");
            table = await hero.Apply(ResolveChoice(table, "finish"), game.Token);
            Assert.Null(table.Action.Choice);
        }
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(4, 5)]
    public async Task CarriedEnduranceModifierAppliesToStrainCostsSufferingAndRest(int startingStrain, int restDamage)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
            var scout = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            scout["strain"] = 2;
            scout["health"] = 10;
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse($$$"""
                {"id":"drill-endurance","schemaVersion":1,"source":{"kind":"card","ref":"hero-advance"},
                 "mode":"triggered","timing":["mission.start"],"operations":[
                   {"type":"modifyStat","stat":"strain","delta":1,"target":{"kind":"self"},"duration":{"type":"task"}},
                   {"type":"damage","amount":4,"target":{"kind":"self"}},
                   {"type":"strain","amount":{{{startingStrain}}},"target":{"kind":"self"}}
                 ]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"drill-effort","schemaVersion":1,"source":{"kind":"card","ref":"hero-advance"},
                 "mode":"activated","timing":["effect.activate"],"cost":{"strain":1},"operations":[
                   {"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}}
                 ]}
                """));
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        Assert.Equal(Math.Min(3, startingStrain), scout.Strain);
        Assert.Equal(4 + Math.Max(0, startingStrain - 3), scout.Damage);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队先手" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        if (startingStrain == 2)
        {
            var action = Assert.Single(table.Action.Available, option => option.Type == "effect.activate" && option.Enabled);
            table = await hero.Apply(new { type = "effect.activate", effectId = action.Id }, game.Token);
            Assert.Equal(3, CurrentScout().Strain);
        }
        Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate" && option.Enabled);
        table = await hero.Apply(new { type = "figure.rest", figureId = scout.Id }, game.Token);
        Assert.Equal(0, CurrentScout().Strain);
        Assert.Equal(restDamage, CurrentScout().Damage);

        FigureView CurrentScout() => table.Figures.Single(figure => figure.Id == scout.Id);
    }

    [Theory]
    [InlineData("holder", "guard", true)]
    [InlineData("holder", "guard", false, "ranged")]
    [InlineData("guard", "holder", true)]
    [InlineData("holder companion", "guard", true)]
    [InlineData("ally", "guard", false)]
    [InlineData("guard", "ally", false)]
    [InlineData("ally companion", "guard", false)]
    public async Task CarriedCardOffersDiceReplacementForHolderAndBoundCompanion(
        string attackerRole, string targetRole, bool offersReplacement, string holderWeaponType = "melee")
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
            var units = package["units"]!.AsArray();
            var guide = units.Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
            guide["figures"] = 1;
            guide["strain"] = 4;
            var guard = units.Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            guard["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
            var companion = units.Single(unit => (string?)unit!["id"] == "p2-unit-2")!;
            companion["figures"] = 1;
            companion["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
            var allyCompanion = companion.DeepClone();
            allyCompanion["id"] = "practice-rover";
            allyCompanion["name"] = "练习漫游车";
            units.Add(allyCompanion);
            Card(package, "hero-start")["weapon"]!["attack"]!["type"] = holderWeaponType;

            var effects = package["effects"]!.AsArray();
            foreach (var (unitId, companionId) in new[] { ("p2-unit-3", "p2-unit-2"), ("p2-unit-1", "practice-rover") })
                effects.Add(JsonNode.Parse($$"""
                    {"id":"companion-for-{{unitId}}","schemaVersion":1,"source":{"kind":"unit","ref":"{{unitId}}"},
                     "mode":"triggered","timing":["mission.start"],
                     "operations":[{"type":"deployCompanion","unitDefId":"{{companionId}}","owner":{"kind":"self"} }]}
                    """));
            if (attackerRole.EndsWith("companion", StringComparison.Ordinal))
                effects.Add(JsonNode.Parse($$"""
                    {"id":"companion-practice","schemaVersion":1,
                     "source":{"kind":"unit","ref":"{{(attackerRole == "holder companion" ? "p2-unit-3" : "p2-unit-1")}}"},
                     "mode":"triggered","timing":["activation.start"],"operations":[
                       {"type":"extraAttack","attacker":{"kind":"context","selector":"source.companion"} }]}
                    """));
            effects.Add(JsonNode.Parse("""
                {"id":"reaction-drill","schemaVersion":1,"nameZh":"反应训练",
                 "source":{"kind":"card","ref":"hero-advance","attackScope":{"kind":"attacker"}},
                 "mode":"activated","timing":["attack.dicePool"],"cost":{"exhaust":true},
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"attack.dicePool.attack","operator":"gt","value":0},
                   {"type":"any","any":[
                     {"type":"all","all":[
                       {"type":"compare","ref":"attack.attacker","operator":"eq","value":{"ref":"source.figure"}},
                       {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"melee"}]},
                     {"type":"compare","ref":"attack.attacker","operator":"eq","value":{"ref":"source.companion"}},
                     {"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.figure"}}
                   ]}
                 ]},
                 "operations":[{"type":"replaceDie","pool":"attack","chooseFrom":"required",
                   "chooseTo":true,"differentFrom":true}]}
                """));
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var initial = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);

        var holder = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var ally = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p2-unit-1");
        var guard = initial.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        var holderCompanion = CompanionOf(holder);
        var allyCompanion = CompanionOf(ally);
        var actor = Figure(attackerRole);
        var target = Figure(targetRole);
        var activating = attackerRole switch
        {
            "holder companion" => holder,
            "ally companion" => ally,
            _ => actor
        };
        var attackingPlayer = actor.Owner == "p1" ? officer : hero;
        await MoveTo(actor, 5, 4);
        await MoveTo(target, 4, 4);
        await attackingPlayer.Apply(new { type = "activation.passTurn", seat = actor.Owner, reason = "设置出手方" }, game.Token);
        var table = await attackingPlayer.Apply(new { type = "activation.start", groupId = activating.GroupId }, game.Token);
        if (attackerRole.EndsWith("companion", StringComparison.Ordinal))
        {
            if (table.Action.Choice?.Kind == "attack.target")
                table = await attackingPlayer.Apply(ResolveChoice(table, target.Id), game.Token);
        }
        else
            table = await attackingPlayer.Apply(new
            {
                type = "attack.declare", attackerFigureId = actor.Id, target = new { kind = "figure", id = target.Id }
            }, game.Token);

        if (table.Action.Choice?.Kind == "attack.cell")
            table = await attackingPlayer.Apply(ResolveChoice(table, table.Action.Choice.Options![0].Id), game.Token);

        if (offersReplacement)
        {
            if (attackingPlayer == officer)
            {
                Assert.Equal("p2", table.Action.WaitingFor);
                Assert.Null(table.Action.Choice?.Options);
                table = await hero.View(view => view.Seq == table.Seq, game.Token);
            }
            Assert.Equal("effect", table.Action.Choice?.Kind);
            table = await hero.Apply(ResolveChoice(table, "activate"), game.Token);
            var original = Assert.Single(table.Action.Choice!.Options!).Id;
            table = await hero.Apply(ResolveChoice(table, original), game.Token);
            var replacement = table.Action.Choice!.Options!.First().Id;
            Assert.NotEqual(original, replacement);
            table = await hero.Apply(ResolveChoice(table, replacement), game.Token);
            Assert.Contains(Assert.Single(table.Rolls).Dice, die => die.DieId == replacement);
            Assert.True(CardExhausted(table));
        }
        else
        {
            Assert.NotEqual("effect", table.Action.Choice?.Kind);
            Assert.Single(table.Rolls);
            if (attackingPlayer == officer)
                table = await hero.View(view => view.Seq == table.Seq, game.Token);
            Assert.False(CardExhausted(table));
        }

        FigureView CompanionOf(FigureView owner)
        {
            var group = Assert.Single(initial.Groups, item => item.CompanionOfFigureId == owner.Id);
            return Assert.Single(initial.Figures, figure => figure.GroupId == group.Id);
        }

        FigureView Figure(string role) => role switch
        {
            "holder" => holder,
            "ally" => ally,
            "holder companion" => holderCompanion,
            "ally companion" => allyCompanion,
            _ => guard
        };

        async Task MoveTo(FigureView figure, int x, int y)
        {
            var player = figure.Owner == "p1" ? officer : hero;
            await player.Apply(new { type = "figure.move", figureId = figure.Id, x, y, reason = "布置棋子" }, game.Token);
        }

        bool CardExhausted(TableView view) => Assert.Single(
            view.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards, card => card.DefId == "hero-advance").Exhausted;
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false, true)]
    public async Task CarriedModificationRespondsOnlyToMeleeFromTheSpecifiedEffect(
        bool inserted, bool attached, bool leaveRifleBehind, bool borrowed = false)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var effects = package["effects"]!.AsArray();
            foreach (var id in new[] { "hero-start-attack", "guide-start-attack", "reward-attack" })
                effects.Remove(effects.Single(effect => (string?)effect!["id"] == id));

            effects.Add(JsonNode.Parse("""
                {"id":"scout-probe-reach","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"passive","timing":["attack.targetCheck"],
                 "conditions":{"type":"compare","ref":"attack.sourceEffect","operator":"eq","value":"scout-probe"},
                 "operations":[{"type":"extendAttackReach","reach":2}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"probe-blade","schemaVersion":1,
                 "source":{"kind":"card","ref":"reward","weaponScope":"holderAttack"},
                 "mode":"triggered","timing":["attack.beforeSurges"],
                 "conditions":{"type":"all","all":[
                   {"type":"compare","ref":"attack.sourceEffect","operator":"eq","value":"scout-probe"},
                   {"type":"compare","ref":"attack.weaponType","operator":"eq","value":"melee"}]},
                 "operations":[{"type":"modifyRoll","roll":"current","field":"damage","delta":3}]}
                """));

            if (borrowed)
                effects.Add(JsonNode.Parse("""
                    {"id":"call-probe","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                     "mode":"triggered","timing":["activation.start"],
                     "operations":[{"type":"resolveAbility","effectId":"scout-probe"}]}
                    """));
            effects.Add(JsonNode.Parse(inserted ? """
                {"id":"scout-probe","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"triggered","timing":["activation.start"],
                 "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack",
                   "attack":{"type":"melee","dice":["strike"]}}]}
                """ : """
                {"id":"scout-probe","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"activated","timing":["effect.activate"],
                 "operations":[{"type":"extraAttack","attacker":{"kind":"self"},"requireCandidate":true,
                   "attack":{"type":"melee","dice":["strike"]}},
                   {"type":"extraAttack","attacker":{"kind":"self"},"attack":{"type":"ranged","dice":["aim"]}}]}
                """));
            if (borrowed)
            {
                effects.Last()!["mode"] = "activated";
                effects.Last()!["timing"] = JsonNode.Parse("""["effect.activate"]""");
            }
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var staff = (string)Owned(campaign, "guide-start", "guide")["id"]!;
        var blade = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var saved = await Save(game, new
        {
            transfers = new[] { new { ownedCardId = staff, heroId = "scout" } },
            weaponAttachments = attached ? new[] { new { modificationOwnedCardId = blade, weaponOwnedCardId = rifle } } : [],
            leftBehindCardIds = leaveRifleBehind ? new[] { rifle } : []
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(game.Token));
        game.Version++;

        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var staffCard = Assert.Single(table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards,
            card => card.OwnedCardId == staff);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 3, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        if (inserted)
        {
            Assert.Equal("action.inserted", table.Action.Choice?.Kind);
            table = await hero.Apply(ResolveChoice(table, "attack"), game.Token);
        }
        else
        {
            var action = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");
            table = await hero.Apply(new { type = "effect.activate", effectId = action.Id }, game.Token);
        }

        table = await FinishAttacks(table);
        Assert.Equal(inserted ? 1 : 2, table.Rolls.Count);
        var melee = table.Rolls[0];
        Assert.Null(melee.WeaponCardId);
        Assert.False(melee.Measure!.Ranged);
        Assert.Equal(2, melee.Measure.Distance);
        Assert.Equal(attached && !leaveRifleBehind ? 3 : 0, melee.Modifiers.Damage);
        if (!inserted)
        {
            Assert.True(table.Rolls[1].Measure!.Ranged);
            Assert.Equal(0, table.Rolls[1].Modifiers.Damage);
        }

        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置相邻守卫" }, game.Token);
        table = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = scout.Id, target = new { kind = "figure", id = guard.Id }
        }, game.Token);
        if (table.Action.Choice?.Kind == "attack.weapon")
            table = await hero.Apply(ResolveChoice(table, staffCard.Id), game.Token);
        table = await FinishAttacks(table);
        Assert.Equal(staffCard.Id, table.Rolls[^1].WeaponCardId);
        Assert.Equal(0, table.Rolls[^1].Modifiers.Damage);

        async Task<TableView> FinishAttacks(TableView current)
        {
            for (var step = 0; current.Action.Choice is { } choice && step < 8; step++)
            {
                var option = choice.Options!.FirstOrDefault(item => item.Id == "finish")
                    ?? choice.Options!.Single(item => item.Id == guard.Id);
                current = await hero.Apply(ResolveChoice(current, option.Id), game.Token);
            }
            Assert.Null(current.Action.Choice);
            Assert.All(current.Rolls, roll => Assert.True(roll.Applied));
            return current;
        }
    }

    [Theory]
    [InlineData("use")]
    [InlineData("skip")]
    [InlineData("no melee")]
    public async Task DefensiveEffectExhaustsOnlyTheHoldersCarriedMeleeWeaponAndSignalsCompletion(string choice)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var guard = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!;
            guard["attack"] = JsonNode.Parse("""{"type":"melee","dice":["strike"]}""");
            var strike = package["dice"]!.AsArray().Single(die => (string?)die!["id"] == "strike")!;
            foreach (var face in strike["faces"]!.AsArray())
                face!["surge"] = 0;
            if (choice != "no melee")
            {
                Card(package, "hero-advance")["itemCategory"] = "weapon";
                Card(package, "hero-advance")["weapon"] = Card(package, "guide-start")["weapon"]!.DeepClone();
                package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!.AsArray().Add("hero-advance");
            }
            var effects = package["effects"]!.AsArray();
            effects.Add(JsonNode.Parse("""
                {"id":"defensive-drill","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"activated","timing":["attack.roll"],
                 "conditions":{"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.figure"}},
                 "completion":{"targetRef":"usedWeapon"},
                 "operations":[{"type":"exhaust","weaponOf":"source.figure","weaponType":"melee","storeAs":"usedWeapon",
                   "onSuccess":[{"type":"modifyRoll","roll":"current","field":"block","delta":1}]}]}
                """));
            effects.Add(JsonNode.Parse("""
                {"id":"defensive-drill-completion","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                 "mode":"triggered","timing":["effect.after"],
                 "conditions":{"type":"compare","ref":"effect.id","operator":"eq","value":"defensive-drill"},
                 "operations":[{"type":"changeMarker","markerId":"charge","delta":1,"target":{"kind":"self"}}]}
                """));
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var initial = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var defender = Assert.Single(initial.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var attacker = initial.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = defender.Id, x = 4, y = 4, reason = "布置棋子" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = attacker.Id, x = 5, y = 4, reason = "布置棋子" }, game.Token);
        await officer.Apply(new { type = "activation.passTurn", seat = "p1", reason = "设置出手方" }, game.Token);
        await officer.Apply(new { type = "activation.start", groupId = attacker.GroupId }, game.Token);
        var attack = await officer.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.Id, target = new { kind = "figure", id = defender.Id }
        }, game.Token);
        var table = await hero.View(view => view.Seq == attack.Seq, game.Token);
        CardView Carried(TableView view, string id) =>
            Assert.Single(view.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards, card => card.DefId == id);

        if (choice == "no melee")
            Assert.Null(table.Action.Choice);
        else
        {
            Assert.Equal("effect", table.Action.Choice?.Kind);
            table = await hero.Apply(ResolveChoice(table, choice == "skip" ? "@skip" : "activate"), game.Token);
            if (choice == "use")
            {
                var weapon = Assert.Single(table.Action.Choice!.Options!);
                Assert.Equal(Carried(table, "hero-advance").Id, weapon.Id);
                table = await hero.Apply(ResolveChoice(table, weapon.Id), game.Token);
            }
            Assert.Equal(choice == "use", Carried(table, "hero-advance").Exhausted);
        }
        Assert.False(Carried(table, "hero-start").Exhausted);
        Assert.Equal(choice == "use" ? 1 : 0, Assert.Single(table.Rolls).Modifiers.Block);
        var defenderAfter = table.Figures.Single(figure => figure.Id == defender.Id);
        Assert.Equal(choice == "use" ? 1 : 0, defenderAfter.Markers?.SingleOrDefault(marker => marker.Id == "charge")?.Count ?? 0);
    }

    [Theory]
    [InlineData(1, "改装槽已满")]
    [InlineData(2, "特性相同")]
    public async Task RejectsExcessSlotsAndDuplicateTraits(int slots, string reason)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "hero-start")["weapon"]!["modificationSlots"] = slots;
            Card(package, "hero-advance")["modification"] = Card(package, "reward")["modification"]!.DeepClone();
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        var spare = (string)Owned(campaign, "hero-advance", "scout")["id"]!;
        using var rejected = await Save(game, new
        {
            weaponAttachments = new[]
            {
                new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle },
                new { modificationOwnedCardId = spare, weaponOwnedCardId = rifle }
            }
        });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var error = await rejected.Content.ReadFromJsonAsync<JsonObject>(game.Token);
        Assert.Contains(reason, (string?)error!["error"]);
    }

    [Fact]
    public async Task CarriedHeroModificationAddsASlotToTheHoldersWeapons()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "hero-start")["preparation"]!["heroMods"] = new JsonObject
            {
                ["modificationSlots"] = 1
            };
            Card(package, "hero-advance")["modification"] = JsonNode.Parse(
                """{"weaponType":"ranged","traits":["stability"]}""");
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
        });
        var campaign = await JoinHeroes(game);
        var weapon = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var firstModification = (string)Owned(campaign, "reward", "scout")["id"]!;
        var secondModification = (string)Owned(campaign, "hero-advance", "scout")["id"]!;

        using var equipped = await Save(game, new
        {
            weaponAttachments = new[]
            {
                new { modificationOwnedCardId = firstModification, weaponOwnedCardId = weapon },
                new { modificationOwnedCardId = secondModification, weaponOwnedCardId = weapon }
            }
        });

        Assert.True(equipped.IsSuccessStatusCode, await equipped.Content.ReadAsStringAsync(game.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModificationSlotsUseNewAttachmentsWhenLeavingAWeaponBehind(bool previouslyAttached)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "reward")["preparation"] = JsonNode.Parse("""{"heroMods":{"modificationSlots":1}}""");
            Card(package, "hero-advance")["modification"] = JsonNode.Parse(
                """{"weaponType":"ranged","traits":["grip"]}""");
            Card(package, "hero-veteran")["itemCategory"] = "weapon";
            Card(package, "hero-veteran")["weapon"] = JsonNode.Parse(
                """{"attack":{"type":"ranged","dice":["aim"]},"modificationSlots":0}""");
            var starts = package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!.AsArray();
            starts.Add("hero-advance");
            starts.Add("hero-veteran");
        });
        var campaign = await JoinHeroes(game);
        string Id(string id) => (string)Owned(campaign, id, "scout")["id"]!;
        var bonus = new { modificationOwnedCardId = Id("reward"), weaponOwnedCardId = Id("hero-start") };
        var grip = new { modificationOwnedCardId = Id("hero-advance"), weaponOwnedCardId = Id("hero-veteran") };
        if (previouslyAttached)
        {
            using var first = await Save(game, new { weaponAttachments = new[] { bonus } });
            Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync(game.Token));
            game.Version++;
            await using var officer = new TableSession(app, game.OfficerId);
            await officer.Connect(await game.Open("first"), "守卫", game.Token);
            game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
            await game.Change(game.HeroHttp, "finish");
            await game.Change(game.OfficerHttp, "finish");
        }
        using var changed = await Save(game, new
        {
            leftBehindCardIds = new[] { Id("hero-start") },
            weaponAttachments = previouslyAttached ? new[] { grip } : new[] { grip, bonus }
        });
        Assert.Equal(previouslyAttached ? HttpStatusCode.OK : HttpStatusCode.Conflict, changed.StatusCode);
    }

    [Fact]
    public async Task ShopRecognizesAnAdditionalSlotFromACarriedHeroCard()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var bonusCard = Card(package, "hero-advance");
            bonusCard["preparation"] ??= new JsonObject();
            bonusCard["preparation"]!["heroMods"] = new JsonObject
            {
                ["modificationSlots"] = 1
            };
            package["storybooks"]![0]!["preparation"]!["decks"]![1]!["startingCardIds"]!
                .AsArray().Add("hero-advance");
            Card(package, "shop-item")["modification"] = JsonNode.Parse(
                """{"weaponType":"ranged","traits":["stability"]}""");
        });
        var campaign = await JoinHeroes(game);
        var weapon = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var installed = (string)Owned(campaign, "reward", "scout")["id"]!;
        using var equipped = await Save(game, new
        {
            weaponAttachments = new[] { new { modificationOwnedCardId = installed, weaponOwnedCardId = weapon } }
        });
        Assert.True(equipped.IsSuccessStatusCode, await equipped.Content.ReadAsStringAsync(game.Token));

        game.Version++;
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;

        var view = await game.Read(game.HeroHttp);
        var target = Assert.Single(view["preparation"]!["shopModificationTargets"]!["shop-item"]!.AsArray())!;
        Assert.Equal("scout", (string?)target["heroId"]);
        Assert.Contains(weapon, target["weaponOwnedCardIds"]!.AsArray()
            .Select(card => (string?)card).OfType<string>());
    }

    [Theory]
    [InlineData(1, "stability")]
    [InlineData(2, "sight")]
    public async Task ShopListsCompatibleOwnedWeaponsAndAllowsPurchaseWithoutOne(int slots, string trait)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            Card(package, "hero-start")["weapon"]!["modificationSlots"] = slots;
            Card(package, "guide-start")["weapon"]!["modificationSlots"] = 1;
            Card(package, "shop-item")["modification"] = new JsonObject
            {
                ["weaponType"] = "ranged", ["traits"] = new JsonArray(trait)
            };
        });
        var campaign = await JoinHeroes(game);
        var rifle = (string)Owned(campaign, "hero-start", "scout")["id"]!;
        var sight = (string)Owned(campaign, "reward", "scout")["id"]!;
        campaign = await game.Change(game.HeroHttp, "adjust", new
        {
            reason = "补记备用装备",
            addCards = new[] { new { cardDefId = "hero-start", heroId = "scout" } }
        });
        var spare = (string)Assert.Single(campaign["ownedCards"]!.AsArray(), card =>
            (string?)card!["cardDefId"] == "hero-start" && (string?)card["id"] != rifle)!["id"]!;
        using var equipped = await Save(game, new
        {
            weaponAttachments = new[] { new { modificationOwnedCardId = sight, weaponOwnedCardId = rifle } }
        });
        Assert.True(equipped.IsSuccessStatusCode, await equipped.Content.ReadAsStringAsync(game.Token));
        game.Version++;
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;

        AssertCandidate(await game.Read(game.HeroHttp));
        Assert.Null((await game.Read(game.OfficerHttp))["preparation"]!["shopModificationTargets"]);

        var sold = await game.Change(game.HeroHttp, "sell", new { ownedCardId = spare });
        Assert.Empty(Targets(sold));
        AssertCandidate(await game.Change(game.HeroHttp, "undo"));
        Assert.Empty(Targets(await game.Change(game.HeroHttp, "sell", new { ownedCardId = spare })));

        var purchased = await game.Change(game.HeroHttp, "buy", new { cardDefId = "shop-item", heroId = "guide" });
        Assert.Equal("guide", (string?)Owned(purchased, "shop-item", "guide")["heroId"]);
        Assert.Null(purchased["preparation"]!["shopModificationTargets"]);
        Assert.Empty(Targets(await game.Change(game.HeroHttp, "undo")));

        void AssertCandidate(JsonObject view)
        {
            var target = Assert.Single(Targets(view))!;
            Assert.Equal("scout", (string?)target["heroId"]);
            Assert.Equal(spare, (string?)Assert.Single(target["weaponOwnedCardIds"]!.AsArray()));
        }

        static JsonArray Targets(JsonObject view) =>
            view["preparation"]!["shopModificationTargets"]!["shop-item"]!.AsArray();
    }

    [Fact]
    public async Task ShopCanPreviewModificationsAfterBuyingAThirdWeaponBeforeLoadout()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(offerUpgrades: true, configure: package =>
        {
            ConfigureWeapons(package);
            foreach (var id in new[] { "hero-advance", "shop-reserve" })
            {
                Card(package, id)["itemCategory"] = "weapon";
                Card(package, id)["weapon"] = Card(package, "hero-start")["weapon"]!.DeepClone();
            }
            Card(package, "shop-item")["modification"] = JsonNode.Parse(
                """{"weaponType":"ranged","traits":["grip"]}""");
            var preparation = package["storybooks"]![0]!["preparation"]!;
            preparation["decks"]![2]!["cardIds"]!.AsArray().Add("shop-reserve");
            preparation["shop"]!["drawPerTier"] = 2;
        });
        await JoinHeroes(game);
        var room = await game.Open("first");
        await using var officer = new TableSession(app, game.OfficerId);
        await officer.Connect(room, "守卫", game.Token);
        game.Version = (await game.Settle(officer)).CampaignVersion!.Value;
        await game.Change(game.HeroHttp, "buy", new { cardDefId = "hero-advance", heroId = "scout" });
        await game.Change(game.HeroHttp, "finish-class");
        var bought = await game.Change(game.HeroHttp, "buy", new { cardDefId = "shop-reserve", heroId = "scout" });

        var spare = (string)Owned(bought, "shop-reserve", "scout")["id"]!;
        var saved = await game.Read(game.HeroHttp);
        var target = Assert.Single(saved["preparation"]!["shopModificationTargets"]!["shop-item"]!.AsArray())!;
        Assert.Equal(3, target["weaponOwnedCardIds"]!.AsArray().Count);
        Assert.Contains(target["weaponOwnedCardIds"]!.AsArray(), item => (string?)item == spare);
        await game.Change(game.HeroHttp, "finish");
        await game.Change(game.OfficerHttp, "finish");
        using var blocked = await Save(game, new { });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var allowed = await Save(game, new { leftBehindCardIds = new[] { spare } });
        Assert.True(allowed.IsSuccessStatusCode, await allowed.Content.ReadAsStringAsync(game.Token));
    }

    [Theory]
    [InlineData(0, 4, 2)]
    [InlineData(1, 2, 0)]
    public async Task StoryLimitsHeroDamageRecoveryToListedCards(int throughRound, int afterAbility, int afterCard)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            package["scenarios"]![0]!["script"]!["heroDamageRecoveryLimit"] = JsonNode.Parse(
                $$"""{"throughRound":{{throughRound}},"cardDefIds":["hero-start"]}""");
            foreach (var (id, kind, reference) in new[] { ("rally", "unit", "p2-unit-3"), ("medkit", "card", "hero-start") })
                package["effects"]!.AsArray().Add(JsonNode.Parse($$$"""
                    {"id":"{{{id}}}","schemaVersion":1,"source":{"kind":"{{{kind}}}","ref":"{{{reference}}}"},
                     "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0},
                     "operations":[{"type":"recover","resource":"damage","amount":2,"target":{"kind":"self"}}]}
                    """));
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await hero.Apply(new { type = "figure.adjust", figureId = scout.Id, damage = 4 }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        Assert.Equal(1, table.Round);

        foreach (var (effectId, expected) in new[] { ("rally", afterAbility), ("medkit", afterCard) })
        {
            var action = Assert.Single(table.Action.Available, option => option.Id.Contains(effectId));
            table = await hero.Apply(new { type = "effect.activate", effectId = action.Id }, game.Token);
            Assert.Equal(expected, table.Figures.Single(figure => figure.Id == scout.Id).Damage);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualRollUsesScenarioAttackWhileItApplies(bool unarmed)
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            var unit = package["units"]!.AsArray().Single(row => (string?)row!["id"] == "p2-unit-3")!;
            unit["attack"]!["type"] = "ranged";
            package["scenarios"]![0]!["attackOverrides"] = JsonNode.Parse("""
                [{"unitDefId":"p2-unit-3","attack":{"type":"melee","dice":["strike","strike"]}}]
                """);
            package["scenarios"]![0]!["attackOverrides"]![0]!["unarmed"] = unarmed;
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        var scout = table.Figures.Single(figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.UnitDefId == "p1-unit-1");
        var weapon = table.Zones.Single(z => z.Id == "p2-hero-scout").Cards.Single(c => c.DefId == "hero-start");
        foreach (var faceUp in new[] { false, true })
        {
            await hero.Apply(new
            {
                type = "card.move", cardId = weapon.Id, toZoneId = "p2-hero-scout", faceUp,
                reason = faceUp ? "归还装备" : "收走装备"
            }, game.Token);
            var rolled = await hero.Apply(new
            {
                type = "attack.roll", attackerFigureId = scout.Id, targetFigureId = guard.Id,
                attackDice = new[] { "aim" }, defenseDice = new[] { "guard" }
            }, game.Token);
            var roll = rolled.Rolls[^1];
            Assert.Equal(unarmed && faceUp, roll.Measure!.Ranged);
            Assert.Equal(unarmed && faceUp ? weapon.Id : null, roll.WeaponCardId);
            Assert.Equal("aim", roll.Dice[0].DieId);
        }
    }

    [Fact]
    public async Task UnarmedAttackAppliesOnlyWhileTheHeroHasNoUsableWeapon()
    {
        await using var app = new TactableApp();
        using var game = new PreparationGame(app);
        await game.Setup(configure: package =>
        {
            ConfigureWeapons(package);
            package["scenarios"]![0]!["attackOverrides"] = JsonNode.Parse("""
                [{"unitDefId":"p2-unit-3","unarmed":true,"attack":{"type":"melee","dice":["strike","strike"]}}]
                """);
        });
        await JoinHeroes(game);
        var room = await game.Open("first", game.HeroHttp);
        await using var hero = new TableSession(app, game.HeroId);
        await using var officer = new TableSession(app, game.OfficerId);
        var table = await hero.Connect(room, "巡线队", game.Token);
        await officer.Connect(room, "守卫", game.Token);
        var weapon = table.Zones.Single(zone => zone.Id == "p2-hero-scout").Cards.Single(card => card.DefId == "hero-start");
        var scout = Assert.Single(table.Figures, figure => figure.UnitDefId == "p2-unit-3");
        var guard = table.Figures.First(figure => figure.Owner == "p1" && figure.UnitDefId == "p1-unit-1");
        await hero.Apply(new { type = "figure.move", figureId = scout.Id, x = 5, y = 4, reason = "布置巡线员" }, game.Token);
        await officer.Apply(new { type = "figure.move", figureId = guard.Id, x = 4, y = 4, reason = "布置守卫" }, game.Token);
        await hero.Apply(new { type = "activation.passTurn", seat = "p2", reason = "巡线队开始任务" }, game.Token);
        table = await hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, game.Token);
        var armed = Assert.Single(table.Action.Available, option => option.Type == "attack");
        Assert.Equal("攻击", armed.Label);
        Assert.Equal(weapon.Id, Assert.Single(armed.Weapons!).CardId);

        table = await hero.Apply(new
        {
            type = "card.move", cardId = weapon.Id, toZoneId = "p2-hero-scout", faceUp = false, reason = "收走武器"
        }, game.Token);
        Assert.Equal("徒手攻击", Assert.Single(table.Action.Available, option => option.Type == "attack").Label);
        var unarmed = await hero.Invoke<AttackPreview>("QueryAttackPreview",
            [new { attackerFigureId = scout.Id, target = new { kind = "figure", id = guard.Id } }], game.Token);
        Assert.True(unarmed.CanSubmit, unarmed.Reason);
        Assert.Equal("melee", unarmed.Weapon.Type);
        Assert.Null(unarmed.Weapon.CardId);
        table = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = scout.Id, target = new { kind = "figure", id = guard.Id }
        }, game.Token);
        Assert.Equal(new[] { "strike", "strike" }, Assert.Single(table.Rolls).Dice
            .Where(die => die.DieId == "strike").Select(die => die.DieId));
    }

    private static void ConfigureWeapons(JsonObject package, bool addInsertedAttack = false, bool addNestedAttack = false,
        string? insertedAttackType = null)
    {
        Card(package, "hero-start")["itemCategory"] = "weapon";
        Card(package, "hero-start")["weapon"] = JsonNode.Parse("""
            {"attack":{"type":"ranged","dice":["aim"]},"surges":[{"cost":1,"damage":2,"textZh":"定点射击"}],"modificationSlots":1}
            """);
        Card(package, "guide-start")["itemCategory"] = "weapon";
        Card(package, "guide-start")["weapon"] = JsonNode.Parse("""
            {"attack":{"type":"melee","dice":["strike"]},"surges":[{"cost":1,"damage":1,"textZh":"精准挥击"}]}
            """);
        package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p1-unit-1")!["health"] = 10;
        Card(package, "reward")["modification"] = JsonNode.Parse("""{"weaponType":"ranged","traits":["sight"]}""");
        var script = package["scenarios"]![0]!["script"]!;
        script["setup"]!["groups"]![0]!["reserve"] = false;
        foreach (var die in package["dice"]!.AsArray())
        {
            var surge = (string?)die!["pool"] == "attack" ? 1 : 0;
            die["faces"] = new JsonArray(Enumerable.Range(0, 6)
                .Select(_ => (JsonNode)new JsonObject { ["accuracy"] = 3, ["surge"] = surge }).ToArray());
        }
        var effects = package["effects"]!.AsArray();
        foreach (var (source, damage) in new[] { ("hero-start", 1), ("reward", 2), ("guide-start", 4) })
            effects.Add(new JsonObject
            {
                ["id"] = source + "-attack",
                ["schemaVersion"] = 1,
                ["source"] = new JsonObject { ["kind"] = "card", ["ref"] = source },
                ["mode"] = "triggered",
                ["timing"] = new JsonArray("attack.roll"),
                ["operations"] = new JsonArray(new JsonObject
                {
                    ["type"] = "modifyRoll", ["roll"] = "current", ["field"] = "damage", ["delta"] = damage
                })
            });
        if (addInsertedAttack)
        {
            var operation = JsonNode.Parse("""
                {"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","weapon":"melee"}
                """)!.AsObject();
            if (insertedAttackType is not null)
                operation["attackType"] = insertedAttackType;
            effects.Add(new JsonObject
            {
                ["id"] = "insert-melee",
                ["schemaVersion"] = 1,
                ["source"] = new JsonObject { ["kind"] = "unit", ["ref"] = "p2-unit-3" },
                ["mode"] = "triggered",
                ["timing"] = new JsonArray("activation.start"),
                ["operations"] = new JsonArray(operation)
            });
        }
        if (addNestedAttack)
            effects.Add(new JsonObject
            {
                ["id"] = "nested-weapon-attack",
                ["schemaVersion"] = 1,
                ["source"] = new JsonObject { ["kind"] = "card", ["ref"] = "reward" },
                ["mode"] = "triggered",
                ["timing"] = new JsonArray("attack.after"),
                ["conditions"] = JsonNode.Parse("{\"type\":\"cardState\",\"ref\":\"self\",\"state\":\"ready\"}"),
                ["operations"] = new JsonArray(JsonNode.Parse("""
                    {"type":"sequence","operations":[{"type":"exhaust","card":"self"},{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"target"},"weapon":"attack.weapon","attackModifiers":{"removeAttackDie":true}}]}
                    """))
            });
    }

    private static JsonNode Card(JsonObject package, string id) =>
        package["cards"]!.AsArray().Single(card => (string?)card!["id"] == id)!;

    private static JsonNode Owned(JsonNode campaign, string def, string hero) =>
        campaign["ownedCards"]!.AsArray().Single(card =>
            (string?)card!["cardDefId"] == def && (string?)card["heroId"] == hero)!;

    private static object ResolveChoice(TableView table, string optionId) => new
    {
        type = "choice.resolve", choiceId = table.Action.Choice!.Id, optionId,
        table.Seq, requestId = Guid.NewGuid()
    };

    private static Task<HttpResponseMessage> Save(PreparationGame game, object body, HttpClient? client = null)
    {
        var request = System.Text.Json.JsonSerializer.SerializeToNode(body)!.AsObject();
        request["version"] = game.Version;
        return (client ?? game.HeroHttp).PutAsJsonAsync($"{game.Path}/preparation/loadout", request, game.Token);
    }

    private static async Task<JsonObject> JoinHeroes(PreparationGame game)
    {
        using var joined = await game.HeroHttp.PostAsync($"{game.Path}/join", null, game.Token);
        joined.EnsureSuccessStatusCode();
        var campaign = (await joined.Content.ReadFromJsonAsync<JsonObject>(game.Token))!;
        game.Version = (int)campaign["version"]!;
        return campaign;
    }
}

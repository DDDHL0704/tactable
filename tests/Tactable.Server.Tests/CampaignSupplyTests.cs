using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Campaigns;
using Tactable.Server.Storage;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class CampaignSupplyTests
{
    [Fact]
    public async Task LegacySupplyIsPublicOnLoadWithoutRevealingOtherPrivateCards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        var kit = Assert.Single(HeroZone(claimed).Cards, card => card.Supply == true);
        await game.Hero.Apply(new { type = "undo" }, token);
        var again = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        Assert.Equal(kit.Id, Assert.Single(HeroZone(again).Cards, card => card.Supply == true).Id);
        // 旧档没有逐箱记录，补给与私有牌都有归属标记。
        var room = Assert.Single(game.Store.LoadActive());
        room.Board.OpenedSupplies.Clear();
        var zone = room.Board.Zones.Single(z => z.Id == HeroZone(claimed).Id);
        for (var i = 0; i < zone.Cards.Count; i++)
            zone.Cards[i] = zone.Cards[i] with { SecretOwner = "p2" };
        game.Store.Save(room);

        var restored = await game.ReconnectHero();
        Assert.Equal(1, restored.Story!.SupplyCrates!.Total);
        Assert.Empty(restored.Story.SupplyCrates.Opened);
        Assert.True(HeroZone(restored).Cards.Length > 1);
        Assert.Equal(kit.Id, Assert.Single(HeroZone(game.OfficerStart!).Cards).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupplyCostOnlySpendsTheHoldersCrateBeforeSettlement(bool pay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = new JsonArray("field-kit", "field-kit", "field-kit");
            package["effects"] = JsonNode.Parse("""
                [{"id":"draw","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"triggered","timing":["mission.start"],"operations":[
                    {"type":"draw","deck":"supply-deck","count":1,"visibility":"owner","destination":"source.cardZone"}]},
                 {"id":"trade","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","timing":["mission.end"],"visibility":"owner",
                  "cost":{"claimedCrate":true,"optional":true},
                  "operations":[{"type":"grantCampaignResource","resource":"credits","amount":80}]}]
                """);
        });
        var scoutCard = Assert.Single(HeroZone(start).Cards, c => c.Supply == true);
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        var extra = Assert.Single(HeroZone(claimed).Cards, c => c.Supply == true && c.Id != scoutCard.Id);
        await game.Hero.Apply(new { type = "card.removeInstance", cardId = extra.Id }, token);
        await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var restored = await game.ReconnectHero();
        var choice = Assert.IsType<ChoiceView>(restored.Action.Choice);
        Assert.Equal(1, game.SavedBoard().SupplyCratesByHero["scout"]);
        var ended = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id,
            optionId = choice.Options!.Single(o => (o.Id == "pay") == pay).Id,
            seq = restored.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Null(ended.Action.Choice);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.Equal(pay ? 0 : 1, Assert.Single(preview.ResourceGrants!, row => row.Editable).CrateCount);
        Assert.Equal(pay ? 355 : 325, Credits(preview.Sides));
        Assert.Equal(pay ? 0 : 1, game.SavedBoard().SupplyCratesByHero["scout"]);
        Assert.Equal(1, restored.Story!.SupplyCrates!.Total);
        Assert.Equal(pay ? 0 : 1, ended.Story.SupplyCrates!.Total);
        Assert.Equal(pay ? 0 : 1, ended.Story.SupplyCrates.ByHero["scout"]);
        Assert.False(Assert.Single(ended.Story.SupplyCrates.Opened).Used);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(true, 0)]
    [InlineData(false, -1)]
    public async Task HeroKeepsOneSupplyAndReturnsTheOtherToTheBottom(bool direct, int keep)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package => ConfigureSupplyPair(package, keep < 0));
        var hero = Hero(start, "scout");
        string[] Order() => game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards.Select(c => c.Id).ToArray();
        var original = Order();
        Assert.Equal(keep < 0 ? 1 : 4, original.Length);
        TableView waiting;
        var active = await game.Activate(start);
        if (direct)
        {
            var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate"
                && option.Label == "领取物品");
            waiting = await game.Hero.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        }
        else
            waiting = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = hero.Id }, token);

        if (keep < 0)
        {
            Assert.Null(waiting.Action.Choice);
            Assert.Equal(original[0], Assert.Single(HeroZone(waiting).Cards, c => c.Supply == true).Id);
            Assert.Empty(Order());
            return;
        }
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Equal(original[..2], choice.Options!.Select(option => option.Id));
        var other = await game.Officer.View(view => view.Action.Choice is not null, token);
        Assert.Null(other.Action.Choice!.Options);
        Assert.Equal(0, other.Action.Choice.OptionCount);
        Assert.DoesNotContain(HeroZone(other).Cards, c => c.Supply == true);
        Assert.DoesNotContain(other.Log, line => line.Text.Contains("行军包"));
        var restored = await game.ReconnectHero();
        Assert.DoesNotContain(HeroZone(game.OfficerStart!).Cards, c => c.Supply == true);
        var pending = Assert.Single(game.Store.LoadActive()).View(Guid.Empty, []);
        foreach (var view in new[] { waiting, other, restored, game.OfficerStart!, pending })
            Assert.DoesNotContain(view.Log.SelectMany(l => l.Changes ?? []), c => c.FromZoneId == "supply-deck");
        var result = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = original[keep],
            seq = restored.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        var card = Assert.Single(HeroZone(result).Cards, c => c.Supply == true);
        Assert.Equal(original[keep], card.Id);
        Assert.Equal("scout", card.HeroId);
        Assert.Equal(original.Skip(2).Append(original[1 - keep]), Order());
        Assert.Equal(direct ? 0 : 1, game.SavedBoard().ClaimedSupplyCrates);
        var officer = await game.Officer.View(view => view.Seq == result.Seq && view.Action.Choice is null, token);
        Assert.Contains(card, HeroZone(officer).Cards);
        AssertHiddenDeck(officer, 3);
        var finished = Assert.Single(game.Store.LoadActive()).View(Guid.Empty, []);
        foreach (var view in new[] { result, officer, finished })
        {
            var received = Assert.Single(view.Log.SelectMany(l => l.Changes ?? []),
                c => c.FromZoneId == "supply-deck" && c.Event != "shuffle");
            Assert.Equal((direct ? "cardMove" : "supply", card.DefId), (received.Kind, received.CardId));
        }
        Assert.Contains(officer.Log, entry => entry.Text.Contains(choice.Options![keep].Label));
        Assert.DoesNotContain(officer.Log, entry => entry.Text.Contains(choice.Options![1 - keep].Label));
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(HeroZone(undone).Cards, c => c.Supply == true);
        Assert.Equal(original, Order());
    }

    private static void ConfigureSupplyPair(JsonObject package, bool single)
    {
        for (var i = 0; i < 4; i++)
            package["cards"]!.AsArray().Add(new JsonObject
            {
                ["id"] = $"kit-{i}", ["name"] = $"行军包{i}", ["deck"] = "补给", ["side"] = "p2"
            });
        package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] =
            single ? new JsonArray("field-kit") : new JsonArray("kit-0", "kit-1", "kit-2", "kit-3");
        package["effects"] = JsonNode.Parse("""
            [{"id":"supply-pair","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
              "mode":"triggered","timing":["interact.beforeSupplyDraw","card.draw"],
              "operations":[{"type":"chooseSupplyPair","prompt":"选择保留的牌"}]},
             {"id":"direct-supply","nameZh":"领取物品","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
              "operations":[{"type":"draw","deck":"supply-deck","count":1,"visibility":"owner","destination":"source.cardZone"}]}]
            """);
    }

    [Fact]
    public async Task ReplacedSupplyIsPrivateDuringChoiceAndAfterClaim()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var copy = new TactableApp();
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            ConfigureWoundedSupply(package);
            ConfigureSupplyPair(package, false);
        });
        var figureId = Hero(start, "scout").Id;
        await game.Hero.Apply(new { type = "figure.adjust", figureId, damage = 20 }, token);
        start = await game.Hero.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        var active = await game.Activate(start);
        Assert.Equal(2, Hero(active, "scout").Speed);
        var initial = Assert.Single(game.Store.LoadActive());
        var deck = initial.Board.Zones.Single(zone => zone.Id == "supply-deck").Cards;

        string[] Views()
        {
            var room = Assert.Single(game.Store.LoadActive());
            string For(Guid id)
            {
                // 两次操作的时间和批次号各自生成，其余字段逐字比较。
                var view = room.View(id, []);
                var log = view.Log.Select(line => line with { At = default }).ToArray();
                var json = JsonSerializer.Serialize(view with { Log = log });
                return json.Replace(log[^1].BatchId!, "batch");
            }
            return [For(Guid.Parse(game.Officer.PlayerId)), For(Guid.Empty)];
        }

        async Task<string[]> Play(TableView ready, string? path = null)
        {
            var effect = Assert.Single(ready.Action.Available, option => option.Type == "effect.activate"
                && option.Label == "领取物品");
            var waiting = await game.Hero.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
            var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
            Assert.Equal(deck[0].Id, choice.Options![0].Id);
            var pending = Views();
            var restored = await game.ReconnectHero(path);
            Assert.Equal(choice.Id, restored.Action.Choice!.Id);
            var reconnected = Views();
            var result = await game.Hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = deck[1].Id,
                seq = waiting.Seq, requestId = Guid.NewGuid().ToString()
            }, token);
            Assert.Equal(deck[1].Id, Assert.Single(HeroZone(result).Cards, c => c.Supply == true).Id);
            return [choice.Options[0].Label, .. pending, .. reconnected, .. Views()];
        }

        // 两条分支从同一步开始，连操作历史一起复制，避免在原库重复写同一步号。
        using (var source = game.Database.Open())
        using (var target = copy.Services.GetRequiredService<Database>().Open())
            source.BackupDatabase(target);
        var before = await Play(active);
        // 只换第一张的定义，第二张和全部实例编号都不动。
        deck[0] = deck[0] with { DefId = "field-kit" };
        copy.Services.GetRequiredService<RoomStore>().Save(initial);
        var after = await Play(await game.ReconnectHero(copy.DataPath), copy.DataPath);
        Assert.NotEqual(before[0], after[0]);
        for (var i = 1; i < before.Length; i++)
            Assert.Equal(before[i], after[i]);
    }

    [Fact]
    public async Task AutomaticSupplyTransferHasAPublicDetailWithoutTheActivationText()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package => package["effects"] = JsonNode.Parse("""
            [{"id":"transfer","nameZh":"递交工具","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
              "mode":"activated","visibility":"owner","timing":["effect.activate"],
              "operations":[{"type":"card.move","card":"source.card",
                "destinationHero":{"kind":"adjacent","objectKind":"hero","relation":"ally"}}]}]
            """));
        await game.Activate(start);
        var held = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        var offer = Assert.Single(held.Action.Available, a => a.Type == "effect.activate" && a.Label == "递交工具");
        var result = await game.Hero.Apply(new { type = "effect.activate", effectId = offer.Id }, token);
        Assert.Null(result.Action.Choice);
        var room = Assert.Single(game.Store.LoadActive());
        var spectator = room.View(Guid.Empty, []);
        Assert.DoesNotContain(spectator.Log, line => line.Text.Contains("递交工具"));
        foreach (var view in new[] { result, room.View(Guid.Parse(game.Officer.PlayerId), []), spectator })
        {
            var move = Assert.Single(view.Log.SelectMany(l => l.Changes ?? []),
                c => c.Kind == "cardMove" && c.FromZoneId == "p2-hero-scout");
            Assert.Equal("p2-hero-hero-2", move.ToZoneId);
            Assert.Equal("field-kit", move.CardId);
        }
    }

    private static void SupplySelection(JsonObject package, int size)
    {
        package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] =
            new JsonArray(Enumerable.Range(0, size).Select(_ => JsonValue.Create("field-kit")).ToArray());
        package["effects"] = JsonNode.Parse("""
            [{"id":"pick","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
              "mode":"triggered","visibility":"owner","timing":["interact.supplyDraw"],
              "conditions":{"type":"compare","ref":"source.isDrawnSupply","operator":"eq","value":true},
              "operations":[{"type":"discard","card":"self"},
                {"type":"chooseSupplyCard","target":{"kind":"self"},"topCount":3,"prompt":"选择补给"}]},
             {"id":"pass","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
              "mode":"triggered","visibility":"owner","timing":["card.draw"],
              "conditions":{"type":"compare","ref":"source.card","operator":"eq","value":{"ref":"card.id"}},
              "operations":[{"type":"exhaust","card":"self"},
                {"type":"card.move","card":"source.card","destinationHero":{"kind":"playerChoice","objectKind":"hero"}}]}]
            """);
    }

    [Fact]
    public async Task PendingCrateSelectionKeepsTheThreeCandidatesPrivate()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var copy = new TactableApp();
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            SupplySelection(package, 5);
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"travel-kit","name":"行路包","deck":"补给","side":"p2"}"""));
        });
        await game.Activate(start);
        var initial = Assert.Single(game.Store.LoadActive());
        using (var source = game.Database.Open())
        using (var target = copy.Services.GetRequiredService<Database>().Open())
            source.BackupDatabase(target);

        async Task<(string Label, string Other, string Spectator)> OpenCrate()
        {
            var waiting = await game.Hero.Apply(new
            {
                type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
            }, token);
            var room = Assert.Single(game.Store.LoadActive());
            string View(Guid id)
            {
                var view = room.View(id, []);
                Assert.DoesNotContain(view.Log.SelectMany(line => line.Changes ?? []), c => c.Kind == "supply");
                var log = view.Log.Select(line => line with { At = default }).ToArray();
                return JsonSerializer.Serialize(view with { Log = log }).Replace(log[^1].BatchId!, "batch");
            }
            return (waiting.Action.Choice!.Options![0].Label, View(Guid.Parse(game.Officer.PlayerId)), View(Guid.Empty));
        }

        var before = await OpenCrate();
        // 保持触发牌不变，只替换三张候选中的第一张。
        var deck = initial.Board.Zones.Single(zone => zone.Id == "supply-deck").Cards;
        deck[1] = deck[1] with { DefId = "travel-kit" };
        copy.Services.GetRequiredService<RoomStore>().Save(initial);
        await game.ReconnectHero(copy.DataPath);
        var after = await OpenCrate();
        Assert.NotEqual(before.Label, after.Label);
        Assert.Equal(before.Other, after.Other);
        Assert.Equal(before.Spectator, after.Spectator);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(3)]
    public async Task SupplySelectionUsesTopInstancesAndOnlyHandsOffTheKeptCard(int size)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package => SupplySelection(package, size));
        string[] Order() => game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards.Select(c => c.Id).ToArray();
        var original = Order();
        await game.Activate(start);
        var waiting = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Equal(original.Skip(1).Take(3), choice.Options!.Select(o => o.Id));
        var opening = SupplyChange(waiting, waiting.Seq);
        Assert.Equal("field-kit", opening.CardId);
        Assert.Null(opening.Used);
        Assert.Null(opening.Revealed);
        var other = await game.Officer.View(view => view.Action.Choice is not null, token);
        Assert.Null(other.Action.Choice!.Options);
        Assert.Equal(0, other.Action.Choice.OptionCount);
        var restored = await game.ReconnectHero();
        Assert.Equal(opening, SupplyChange(restored, waiting.Seq));
        var result = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = original[2],
            seq = restored.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        var recipient = Assert.IsType<ChoiceView>(result.Action.Choice);
        // 同一批次换待选时序号不变，用牌堆张数区分选牌和转交。
        var receiving = await game.Officer.View(view => view.Seq == result.Seq
            && view.Zones.Single(z => z.Id == "supply-deck").Count == size - 2, token);
        Assert.Contains(HeroZone(receiving).Cards, c => c.Id == original[2]);
        var target = Assert.Single(recipient.Options!);
        Assert.Equal(Hero(result, "hero-2").Id, target.Id);
        result = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = recipient.Id, optionId = target.Id,
            seq = result.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        var received = Assert.Single(result.Zones.Single(zone => zone.Id == "p2-hero-hero-2").Cards, c => c.Supply == true);
        Assert.Equal(original[2], received.Id);
        Assert.Equal("hero-2", received.HeroId);
        Assert.True(received.Exhausted);
        Assert.DoesNotContain(HeroZone(result).Cards, c => c.Supply == true);
        Assert.Equal(original.Skip(1).Except([received.Id]).Order(), Order().Order());
        Assert.Equal(1, game.SavedBoard().ClaimedSupplyCrates);
        var officer = await game.Officer.View(view => view.Seq == result.Seq && view.Action.Choice is null, token);
        Assert.Contains(officer.Zones.SelectMany(zone => zone.Cards), c => c.Id == received.Id);
        foreach (var view in new[] { officer, result })
        {
            var closed = SupplyChange(view, waiting.Seq);
            Assert.Equal(opening.CardId, closed.CardId);
            Assert.True(closed.Used);
            Assert.Equal(1, view.Story!.SupplyCrates!.Total);
            Assert.Equal(1, view.Story.SupplyCrates.ByHero["scout"]);
        }
        var reverted = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Null(reverted.Story!.SupplyCrates);
        Assert.Equal(original, Order());
        var replay = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        Assert.Equal(opening, SupplyChange(replay, replay.Seq));
        Assert.Equal(choice.Options!.Select(o => o.Id), replay.Action.Choice!.Options!.Select(o => o.Id));
    }

    [Fact]
    public async Task SupplyStoresPaidAndSufferedStrainAndDiscardsWithTheWholeBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!;
            unit["strain"] = 3;
            package["cards"]!.AsArray().Last()!["supplyBonus"] = JsonNode.Parse("""{"storeStrainUntil":3}""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"count","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"triggered","timing":["figure.strainSuffered"],
                  "operations":[{"type":"extraMovement","target":{"kind":"self"},"points":{"ref":"strain.amount"}}]}]
                """);
        });
        var scout = Hero(start, "scout");
        await game.Activate(start);
        var held = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id
        }, token);
        var kit = Assert.Single(HeroZone(held).Cards, c => c.Supply == true);
        var paid = await game.Hero.Apply(new { type = "action.strainMove" }, token);
        Assert.Equal(0, Hero(paid, "scout").Strain);
        Assert.Equal(2, paid.Action.MovementPoints);
        Assert.Equal(1, Stored(HeroZone(paid)));
        var restored = await game.ReconnectHero();
        Assert.Equal(1, Stored(HeroZone(restored)));
        var pay = new { type = "figure.strain", figureId = scout.Id, amount = 4, mode = "pay" };
        Assert.False((await game.Hero.Do(pay, token)).Ok);
        var suffered = await game.Hero.Apply(new { type = "figure.strain", figureId = scout.Id, amount = 4, mode = "suffer" }, token);
        Assert.Equal(0, Hero(suffered, "scout").Strain);
        Assert.Equal(1, Hero(suffered, "scout").Damage);
        Assert.DoesNotContain(HeroZone(suffered).Cards, c => c.Id == kit.Id);
        Assert.Equal(4, Stored(suffered.Zones.Single(z => z.Id == "p2-discard")));
        Assert.Contains(suffered.Log.SelectMany(line => line.Changes ?? []),
            c => c.Kind == "cardMove" && c.ToZoneId == "p2-discard" && c.CardId == kit.DefId);
        var undo = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(1, Stored(HeroZone(undo)));
        Assert.Equal(0, Hero(undo, "scout").Damage);
        var exact = await game.Hero.Apply(pay with { amount = 2 }, token);
        Assert.Equal(3, Stored(exact.Zones.Single(z => z.Id == "p2-discard")));
        var after = await game.Hero.Apply(pay with { amount = 1 }, token);
        Assert.Equal(1, Hero(after, "scout").Strain);

        int Stored(ZoneView zone) => zone.Cards.Single(c => c.Id == kit.Id).Markers!.Single(m => m.Id == "strain").Count;
    }

    [Fact]
    public async Task DrawingSupplyIntoEachHeroZoneRecordsItsOwnerWithoutClaimingCrates()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = new JsonArray("field-kit", "field-kit");
            package["effects"] = JsonNode.Parse("""
                [{"id":"draw-supply","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"triggered","timing":["mission.start"],"operations":[
                    {"type":"draw","deck":"supply-deck","count":1,"visibility":"owner","destination":"source.cardZone"}]}]
                """);
        });
        var restored = await game.ReconnectHero();
        foreach (var heroId in new[] { "scout", "hero-2" })
        {
            var zoneId = $"p2-hero-{heroId}";
            var drawn = Assert.Single(start.Zones.Single(zone => zone.Id == zoneId).Cards, card => card.Supply == true);
            Assert.Equal(heroId, drawn.HeroId);
            Assert.True(drawn.FaceUp);
            Assert.Equal(drawn, Assert.Single(restored.Zones.Single(zone => zone.Id == zoneId).Cards, card => card.Supply == true));
            Assert.Contains(game.OfficerStart.Zones.Single(zone => zone.Id == zoneId).Cards, card => card.Supply == true);
        }
        Assert.Equal(0, game.SavedBoard().ClaimedSupplyCrates);
        AssertHiddenDeck(restored, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DrawDisplaysOpenAndReservedNamesWithoutPublishingTheGroups(bool direct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var groups = package["scenarios"]![0]!["script"]!["setup"]!["groups"]!.AsArray();
            groups.Add(JsonNode.Parse("""{"ref":"backup","unitDefId":"p1-unit-2","seat":"p1","reserve":true}"""));
            foreach (var unit in package["units"]!.AsArray())
                if ((string?)unit!["id"] is "p1-unit-1" or "p1-unit-2" or "p1-unit-3")
                    unit["nameZh"] = "测试组" + ((string)unit["id"]!)[^1];
            package["effects"] = JsonNode.Parse("""
                [{"id":"open","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                  "mode":"script","visibility":"owner","timing":["mission.start"],
                  "operations":[{"type":"addOpenDeploymentGroup","prompt":"选支援组","unitDefIds":["p1-unit-3"]}]},
                 {"id":"draw","nameZh":"领取物品","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  "operations":[{"type":"draw","deck":"supply-deck","count":1,"visibility":"owner","destination":"source.cardZone"}]},
                 {"id":"inspect","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","visibility":"owner","timing":["interact.supplyDraw","card.draw"],
                  "conditions":{"type":"any","any":[{"type":"compare","ref":"source.isDrawnSupply","operator":"eq","value":true},
                    {"type":"compare","ref":"source.card","operator":"eq","value":{"ref":"card.id"}}]},
                  "operations":[{"type":"showDeploymentRoster"},{"type":"discard","card":"self"}]}]
                """);
        });
        var scout = Hero(start, "scout");
        TableView taken;
        var active = await game.Activate(start);
        if (direct)
        {
            var effect = Assert.Single(active.Action.Available, item => item.Type == "effect.activate" && item.Label == "领取物品");
            taken = await game.Hero.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        }
        else
            taken = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id }, token);
        var other = await game.Officer.View(v => v.Seq == taken.Seq, token);
        var line = Assert.Single(taken.Log, entry => entry.Text.Contains("展示部署牌"));
        Assert.Contains("手牌区「测试组3」，预备区「测试组2」", line.Text);
        Assert.Contains(other.Log, entry => entry.Text == line.Text);
        foreach (var view in new[] { taken, other })
        {
            var shows = view.Log.SelectMany(l => l.Changes ?? []).Where(c => c.Kind == "reveal");
            if (direct)
            {
                Assert.Null(view.Story!.SupplyCrates);
                var revealed = Assert.Single(shows).Revealed;
                Assert.NotNull(revealed);
                Assert.Equal(["p1-unit-3"], revealed);
            }
            else
            {
                Assert.Empty(shows);
                var claim = SupplyChange(view, taken.Seq);
                Assert.Equal("field-kit", claim.CardId);
                Assert.Equal(scout.Id, claim.FigureId);
                Assert.True(claim.Used);
                Assert.NotNull(claim.Revealed);
                Assert.Equal(["p1-unit-3"], claim.Revealed);
                var opened = Assert.Single(view.Story!.SupplyCrates!.Opened);
                Assert.Equal(("scout", "field-kit", true), (opened.HeroId, opened.CardId, opened.Used));
            }
            Assert.Contains(view.Log, entry => entry.Text.Contains("使用补给牌「急修包」"));
            Assert.Contains(view.Log, entry => entry.Text.Contains("弃置补给牌「急修包」"));
        }
        Assert.DoesNotContain(taken.Groups, g => g.UnitDefId is "p1-unit-2" or "p1-unit-3");
        Assert.DoesNotContain(HeroZone(taken).Cards, card => card.Supply == true);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        AssertHiddenDeck(undone, 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClaimIsPublicBelongsToOneHeroAndCanBeUndone(bool manual)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"kit-use","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","timing":["attack.roll"],"textZh":"核对物资","operations":[]}]
                """);
            var effect = package["effects"]![0]!;
            if (manual)
                effect["fallback"] = "manual";
            else
                effect["operations"] = JsonNode.Parse("""[{"type":"exhaust","card":"self"}]""");
        });
        var officerStart = game.OfficerStart!;
        AssertHiddenDeck(start, 1);
        AssertHiddenDeck(officerStart, 1);
        var crate = start.Tokens[0];
        Assert.Equal("crate", crate.Kind);
        Assert.Null(crate.DefId);
        var scout = Hero(start, "scout");
        var guard = officerStart.Figures.First(figure => figure.Owner == "p1");
        var claim = new { type = "token.claimSupply", tokenId = crate.Id, figureId = scout.Id };
        Assert.Equal("先让一个单位行动", (await game.Hero.Do(claim, token)).Error);
        await game.Activate(start);
        Assert.False((await game.Officer.Do(claim, token)).Ok);
        Assert.False((await game.Hero.Do(claim with { figureId = guard.Id }, token)).Ok);
        Assert.False((await game.Hero.Do(claim with { tokenId = start.Tokens[2].Id }, token)).Ok);
        Assert.False((await game.Hero.Do(new { type = "card.draw", fromZoneId = "supply-deck", toZoneId = "p2-play", count = 1 }, token)).Ok);

        var claimed = await game.Hero.Apply(claim, token);
        var publicView = await game.Officer.View(view => view.Seq == claimed.Seq && view.Action.Choice is null, token);
        Assert.DoesNotContain(claimed.Tokens, item => item.Id == crate.Id);
        Assert.Equal(1, claimed.Activation!.ActionsLeft);
        AssertHiddenDeck(claimed, 0);
        var drawn = Assert.Single(HeroZone(claimed).Cards, card => card.Supply == true);
        Assert.Equal("field-kit", drawn.DefId);
        foreach (var view in new[] { claimed, publicView })
        {
            var change = SupplyChange(view, claimed.Seq);
            Assert.Equal(drawn.DefId, change.CardId);
            Assert.Equal(scout.Id, change.FigureId);
            Assert.False(change.Used);
            Assert.Null(change.Revealed);
            var opened = Assert.Single(view.Story!.SupplyCrates!.Opened);
            Assert.Equal(("scout", "field-kit", false), (opened.HeroId, opened.CardId, opened.Used));
        }
        Assert.Equal(manual ? "manual" : null, drawn.Fallback);
        Assert.Contains(drawn, HeroZone(publicView).Cards);
        Assert.True(drawn.FaceUp);
        Assert.Contains(HeroZone(publicView).Cards, card => card.Supply == true);
        Assert.Contains(publicView.Log, entry => entry.Text.Contains("急修包"));
        Assert.Contains(claimed.Log, entry => entry.Text.Contains("巡线员领取物资箱"));
        Assert.Equal(2, claimed.Trackers.Single(tracker => tracker.Id == "threat").Value);

        Assert.False((await game.Hero.Do(claim, token)).Ok);
        var empty = await game.Hero.Do(claim with { tokenId = start.Tokens[1].Id }, token);
        Assert.False(empty.Ok);
        Assert.Equal("补给牌已抽完", empty.Error);
        Assert.False((await game.Hero.Do(new { type = "card.move", cardId = drawn.Id, toZoneId = "p2-hero-hero-2" }, token)).Ok);
        Assert.False((await game.Hero.Do(new { type = "card.draw", fromZoneId = "p2-hero-scout", toZoneId = "p2-hero-hero-2", count = HeroZone(claimed).Cards.Length }, token)).Ok);
        Assert.False((await game.Officer.Do(new { type = "card.removeInstance", cardId = drawn.Id }, token)).Ok);
        Assert.False((await game.Officer.Do(new { type = "card.exhaust", cardId = drawn.Id }, token)).Ok);
        Assert.False((await game.Officer.Do(new { type = "card.shuffle", zoneId = "p2-hero-scout" }, token)).Ok);
        Assert.False((await game.Officer.Do(new { type = "card.move", cardId = drawn.Id, toZoneId = "p2-discard" }, token)).Ok);

        var restored = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(claimed.Seq + 1, restored.Seq);
        AssertHiddenDeck(restored, 1);
        Assert.Equal(start.Tokens, restored.Tokens);
        Assert.DoesNotContain(HeroZone(restored).Cards, card => card.Supply == true);
        Assert.Equal(0, restored.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.Null(restored.Story!.SupplyCrates);
        var replayed = await game.Hero.Apply(claim, token);
        Assert.Contains(drawn, HeroZone(replayed).Cards);
        var exhausted = await game.Hero.Apply(new { type = "card.exhaust", cardId = drawn.Id }, token);
        var seen = await game.Officer.View(view => view.Seq == exhausted.Seq, token);
        foreach (var view in new[] { exhausted, seen })
        {
            var line = Assert.Single(view.Log, entry => entry.Seq == exhausted.Seq && entry.Text.Contains("急修包"));
            Assert.Equal(manual, line.Text.Contains("按牌面手动处理"));
        }
        var discarded = await game.Hero.Apply(new { type = "card.move", cardId = drawn.Id, toZoneId = "p2-discard" }, token);
        Assert.False(Assert.Single(discarded.Story!.SupplyCrates!.Opened).Used);
        Assert.Contains(drawn with { Exhausted = true }, discarded.Zones.Single(zone => zone.Id == "p2-discard").Cards);
        Assert.Contains((await game.Officer.View(view => view.Seq == discarded.Seq, token)).Log,
            entry => entry.Seq == discarded.Seq && entry.Text.Contains("急修包"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiscardResponseRecoversOnlySupplyAndRevealsIt(bool onDraw)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"recover-supply","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"triggered","timing":["card.discard"],"cost":{"exhaustForTask":true,"optional":true},
                  "conditions":{"type":"compare","ref":"card.supply","operator":"eq","value":true},
                  "operations":[{"type":"card.move","card":"card.id","destination":"source.cardZone"}]}]
                """);
            if (onDraw)
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"inspect-again","nameZh":"核对补给","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                     "mode":"triggered","visibility":"owner","timing":["card.draw"],
                     "conditions":{"type":"compare","ref":"source.card","operator":"eq","value":{"ref":"card.id"}},
                     "operations":[{"type":"exhaust","card":"self"}]}
                    """));
        });
        var scout = Hero(start, "scout");
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id
        }, token);
        var supply = Assert.Single(HeroZone(claimed).Cards, item => item.Supply == true);
        var other = Assert.Single(HeroZone(claimed).Cards, item => item.DefId == "hero-start");
        var otherDiscarded = await game.Hero.Apply(new { type = "card.move", cardId = other.Id, toZoneId = "p2-discard" }, token);
        Assert.Null(otherDiscarded.Action.Choice);
        Assert.Contains(otherDiscarded.Zones.Single(zone => zone.Id == "p2-discard").Cards, card => card.Id == other.Id);
        await game.Hero.Apply(new { type = "card.exhaust", cardId = supply.Id }, token);

        var waiting = await game.Hero.Apply(new { type = "card.move", cardId = supply.Id, toZoneId = "p2-discard" }, token);
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Contains(choice.Options!, option => option.Id == "pay");
        var resolved = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = "pay",
            seq = waiting.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Null(resolved.Action.Choice);
        var recipient = resolved.Zones.Single(zone => zone.Id == "p2-hero-hero-2");
        var recovered = Assert.Single(recipient.Cards, card => card.Id == supply.Id);
        Assert.True(recovered.Supply);
        Assert.True(recovered.FaceUp);
        Assert.Equal(onDraw, recovered.Exhausted);
        var checks = resolved.Log.Where(line => line.Seq == resolved.Seq && line.Text.Contains("核对补给"));
        if (onDraw)
            Assert.Equal("横置「急修包」", Assert.Single(checks).Summary);
        else
            Assert.Empty(checks);
        Assert.Equal("hero-2", recovered.HeroId);
        Assert.DoesNotContain(resolved.Zones.Single(zone => zone.Id == "p2-discard").Cards, card => card.Id == supply.Id);
        Assert.True(Assert.Single(recipient.Cards, card => card.DefId == "hero-start").ExhaustedForTask);
        var officer = await game.Officer.View(view => view.Seq == resolved.Seq && view.Action.Choice is null, token);
        Assert.Contains(recovered, officer.Zones.Single(zone => zone.Id == recipient.Id).Cards);
        Assert.Contains(officer.Log, entry => entry.Text.Contains("取回补给牌「急修包」"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdjacentInteractionDrawsPubliclyAndRecordsTheClaim(bool choose)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var opened = await game.Open();
        var crate = opened.Tokens[0];
        var scout = Hero(opened, "scout");
        var interact = new { type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id } };
        Assert.Equal("请先开始激活", (await game.Hero.Do(interact, token)).Error);

        await game.Hero.Apply(new { type = "figure.move", figureId = scout.Id, x = crate.X, y = crate.Y, reason = "布置互动桌面" }, token);
        if (choose)
            await game.Hero.Apply(new { type = "token.place", label = "终端", x = crate.X, y = crate.Y }, token);
        await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        TableView claimed;
        if (choose)
        {
            var paused = await game.Hero.Apply(new { type = "interact", figureId = scout.Id }, token);
            var choice = Assert.IsType<ChoiceView>(paused.Action.Choice);
            Assert.Equal("interact.choose", choice.Kind);
            Assert.Contains(paused.Tokens, item => item.Id == crate.Id);

            var restored = await game.ReconnectHero();
            var option = Assert.Single(restored.Action.Choice!.Options!, item => item.Label.StartsWith("领取"));
            claimed = await game.Hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = option.Id, seq = restored.Seq, requestId = "领取补给"
            }, token);
            Assert.Equal(paused.Seq, claimed.Seq);
            Assert.Null(claimed.Action.Choice);
        }
        else
        {
            claimed = await game.Hero.Apply(interact, token);
        }
        var other = await game.Officer.View(view => view.Seq == claimed.Seq && view.Action.Choice is null, token);
        Assert.DoesNotContain(claimed.Tokens, item => item.Id == crate.Id);
        Assert.Equal("field-kit", Assert.Single(HeroZone(claimed).Cards, card => card.Supply == true).DefId);
        Assert.Contains(HeroZone(other).Cards, card => card.Supply == true);
        Assert.Contains(claimed.Log, entry => entry.Text.Contains("领取物资箱"));
        Assert.Contains(claimed.Log, entry => entry.Text.Contains("急修包"));
        Assert.Contains(other.Log, entry => entry.Text.Contains("急修包"));
        Assert.Equal(2, claimed.Trackers.Single(tracker => tracker.Id == "threat").Value);

        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Tokens, item => item.Id == crate.Id);
        Assert.DoesNotContain(HeroZone(undone).Cards, card => card.Supply == true);
        Assert.Equal(0, undone.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task HeroChoosesTheTestAndDrawsSupplyEvenWhenTheCrateIsDiscarded(int successes)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-3")!;
            unit.AsObject().Remove("attributes");
            unit["fixedAttributeSuccesses"] = successes;
            package["effects"] = JsonNode.Parse("""
                [{"id":"check-supply","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                  "mode":"triggered","timing":["interact.beforeSupplyDraw"],"operations":[
                    {"type":"test","target":{"kind":"context","selector":"interact.figure"},"attributes":["strength","insight"],
                     "difficulty":1,"onFailure":[{"type":"discardSupplyCrate"}]}]}]
                """);
        });
        var crate = start.Tokens[0];
        var scout = Hero(start, "scout");
        await game.Hero.Apply(new { type = "figure.move", figureId = scout.Id, x = crate.X, y = crate.Y, reason = "布置互动桌面" }, token);
        await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        var waiting = await game.Hero.Apply(new { type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id } }, token);
        Assert.Contains(waiting.Tokens, item => item.Id == crate.Id);
        AssertHiddenDeck(waiting, 1);
        var restored = await game.ReconnectHero();
        var choice = Assert.IsType<ChoiceView>(restored.Action.Choice);
        Assert.Equal(waiting.Action.Choice!.Id, choice.Id);
        Assert.Equal("effect", choice.Kind);
        Assert.Equal(["strength", "insight"], choice.Options!.Select(option => option.Id));
        var resolved = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = "insight",
            seq = restored.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.Null(resolved.Action.Choice);
        Assert.DoesNotContain(resolved.Tokens, item => item.Id == crate.Id);
        AssertHiddenDeck(resolved, 0);
        Assert.Single(HeroZone(resolved).Cards, card => card.Supply == true);
        var board = game.SavedBoard();
        Assert.Equal(successes, board.ClaimedSupplyCrates);
        Assert.Equal("insight", Assert.Single(board.Rolls).Label);
        Assert.Equal(1, resolved.Action.ActionsLeft);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Tokens, item => item.Id == crate.Id);
        AssertHiddenDeck(undone, 1);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HeroEffectClaimsOnlyMatchingSupplyAndKeepsTheSearchPrivate(bool hasMatch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"travel-kit","name":"行路包","deck":"补给","side":"p2"}"""));
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = hasMatch
                ? new JsonArray("field-kit", "travel-kit", "field-kit")
                : new JsonArray("travel-kit");
            package["effects"] = JsonNode.Parse("""
                [{"id":"find-supply","nameZh":"检索补给","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{"type":"chooseSupplyCard","target":{"kind":"self"},
                                 "cardDefIds":["field-kit"],"prompt":"选择补给牌"}]}]
                """);
        });

        var scout = Hero(start, "scout");
        var active = await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        var effect = Assert.Single(active.Action.Available, option => option.Type == "effect.activate"
            && option.Label == "检索补给"
            && option.Id?.EndsWith("," + JsonSerializer.Serialize(scout.Id) + "]", StringComparison.Ordinal) == true);
        var originalDeck = game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards.ToArray();
        var result = await game.Hero.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        if (hasMatch)
        {
            var choice = Assert.IsType<ChoiceView>(result.Action.Choice);
            Assert.Equal("field-kit", Assert.Single(choice.Options!).Id);
            AssertHiddenDeck(result, 3);
            var officer = await game.Officer.View(view => view.Action.Choice is not null, token);
            Assert.Null(officer.Action.Choice!.Id);
            Assert.Null(officer.Action.Choice.Options);
            Assert.Equal(0, officer.Action.Choice.OptionCount);
            var restored = await game.ReconnectHero();
            Assert.Equal(choice.Id, restored.Action.Choice!.Id);
            result = await game.Hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = "field-kit",
                seq = restored.Seq, requestId = Guid.NewGuid().ToString()
            }, token);
            var card = Assert.Single(HeroZone(result).Cards, card => card.Supply == true);
            Assert.Equal("field-kit", card.DefId);
            Assert.Null(card.Fallback);
            Assert.Equal("scout", card.HeroId);
            var publicResult = await game.Officer.View(view => view.Seq == result.Seq && view.Action.Choice is null, token);
            Assert.Contains(HeroZone(publicResult).Cards, card => card.Supply == true);
            Assert.Contains(publicResult.Log, item => item.Text.Contains("急修包"));
            Assert.Equal(card.DefId, Assert.Single(publicResult.Log.SelectMany(l => l.Changes ?? []),
                c => c.FromZoneId == "supply-deck" && c.Kind == "cardMove" && c.Event != "shuffle").CardId);
        }
        else
        {
            Assert.DoesNotContain(HeroZone(result).Cards, card => card.Supply == true);
        }

        Assert.Null(result.Action.Choice);
        AssertHiddenDeck(result, hasMatch ? 2 : 1);
        Assert.Equal(0, game.SavedBoard().ClaimedSupplyCrates);
        Assert.Equal(start.Tokens, result.Tokens);
        Assert.Equal(1, result.Action.ActionsLeft);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(2, undone.Action.ActionsLeft);
        Assert.DoesNotContain(HeroZone(undone).Cards, card => card.Supply == true);
        Assert.Equal(originalDeck, game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards);
    }

    [Theory]
    [InlineData("interact")]
    [InlineData("token.pickup")]
    public async Task BoundCompanionCarriesCrateUntilHeroClaimsIt(string operation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var units = package["units"]!.AsArray();
            var drone = units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!.DeepClone();
            drone["id"] = "carrier";
            drone["name"] = "运输机";
            drone["figures"] = 1;
            drone["canCarrySupplyCrates"] = true;
            units.Add(drone);
            package["scenarios"]![0]!["tokens"]![1]!["x"] = 6;
            package["scenarios"]![0]!["tokens"]![1]!["y"] = 2;
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = new JsonArray("field-kit", "field-kit");
            package["effects"] = JsonNode.Parse("""
                [{"id":"arrive","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","timing":["interact.supplyDraw"],
                  "conditions":{"type":"compare","ref":"source.isDrawnSupply","operator":"eq","value":true},
                  "operations":[{"type":"deployCompanion","unitDefId":"carrier",
                    "owner":{"kind":"context","selector":"interact.figure"}}]},
                 {"id":"transport","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","timing":["activation.start"],
                  "operations":[{"type":"insertCompanionActivation","unitDefId":"carrier","oncePerHostActivation":true}]}]
                """);
        });
        var scout = Hero(start, "scout");
        var crate = start.Tokens[1];
        await game.Hero.Apply(new { type = "figure.move", figureId = scout.Id, crate.X, crate.Y, reason = "布置桌面" }, token);
        await game.Activate(start);
        var received = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id }, token);
        var carrier = Assert.Single(received.Figures, figure => figure.UnitDefId == "carrier");
        await game.Hero.Apply(new { type = "round.end" }, token);
        await game.Officer.Apply(new { type = "round.statusDone" }, token);
        var active = await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        Assert.Equal(carrier.Id, active.Activation!.FigureId);
        var pickup = operation == "interact"
            ? (object)new { type = operation, figureId = carrier.Id, target = new { kind = "token", id = crate.Id } }
            : new { type = operation, figureId = carrier.Id, tokenId = crate.Id };
        var picked = await game.Hero.Apply(pickup, token);
        Assert.Equal(1, picked.Activation!.ActionsLeft);
        Assert.Equal(carrier.Id, picked.Tokens.Single(item => item.Id == crate.Id).CarrierFigureId);
        Assert.Equal(1, game.SavedBoard().ClaimedSupplyCrates);
        AssertHiddenDeck(picked, 1);
        var moved = await game.Hero.Apply(new
        {
            type = "figure.move", figureId = carrier.Id, x = crate.X - 1, crate.Y, reason = "移动运输机"
        }, token);
        Assert.Equal(crate.X - 1, moved.Tokens.Single(item => item.Id == crate.Id).X);
        var resumed = await game.Hero.Apply(new { type = "activation.end" }, token);
        Assert.Equal(scout.Id, resumed.Activation!.FigureId);
        var claimed = await game.Hero.Apply(new
        {
            type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id }
        }, token);
        Assert.DoesNotContain(claimed.Tokens, item => item.Id == crate.Id);
        Assert.Equal(2, game.SavedBoard().ClaimedSupplyCrates);
        Assert.Empty(game.SavedBoard().Interaction.Carriers);
        Assert.Equal(2, HeroZone(claimed).Cards.Count(item => item.Supply == true));
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(carrier.Id, undone.Tokens.Single(item => item.Id == crate.Id).CarrierFigureId);
        AssertHiddenDeck(undone, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionSearchGivesItsHeroSupplyAndRemembersEachCrateAcrossRestartAndUndo(bool chooseSupply)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var units = package["units"]!.AsArray();
            var drone = units.Single(unit => (string?)unit!["id"] == "p2-unit-3")!.DeepClone();
            drone["id"] = "practice-drone";
            drone["name"] = "练习无人机";
            drone["figures"] = 1;
            units.Add(drone);
            package["scenarios"]![0]!["tokens"]![1]!["x"] = 6;
            package["scenarios"]![0]!["tokens"]![1]!["y"] = 2;
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] =
                JsonNode.Parse("""["field-kit","field-kit"]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"deploy-drone","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"triggered","timing":["activation.start"],
                  "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  "operations":[{"type":"deployCompanion","unitDefId":"practice-drone","owner":{"kind":"self"}},
                                {"type":"insertCompanionActivation","unitDefId":"practice-drone"}]},
                 {"id":"search-crate","schemaVersion":1,"source":{"kind":"unit","ref":"practice-drone"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
                  "operations":[{"type":"searchSupplyCrate"}]}]
                """);
            if (chooseSupply)
                package["effects"]!.AsArray().Add(JsonNode.Parse("""
                    {"id":"choose-pair","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                     "mode":"triggered","timing":["card.draw"],
                     "operations":[{"type":"chooseSupplyPair","prompt":"选择保留的牌"}]}
                    """));
        });
        var scout = Hero(start, "scout");
        var firstCrate = start.Tokens[0];
        var secondCrate = start.Tokens[1];
        await game.Hero.Apply(new { type = "figure.move", figureId = scout.Id, firstCrate.X, firstCrate.Y, reason = "布置桌面" }, token);

        var active = await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        Assert.Equal("practice-drone", active.Figures.Single(figure => figure.Id == active.Activation!.FigureId).UnitDefId);
        var action = Assert.Single(active.Action.Available, item => item.Type == "effect.activate" && item.Enabled);
        var search = new { type = "effect.activate", effectId = action.Id };
        var pending = await game.Hero.Apply(search, token);
        var choice = Assert.IsType<ChoiceView>(pending.Action.Choice);
        Assert.Equal("effect", choice.Kind);
        Assert.Equal([firstCrate.Id, secondCrate.Id], choice.Options!.Select(option => option.Id));

        var reconnected = await game.ReconnectHero();
        var searched = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = firstCrate.Id,
            seq = reconnected.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        if (chooseSupply)
        {
            var pair = Assert.IsType<ChoiceView>(searched.Action.Choice);
            var second = pair.Options![1].Id;
            searched = await game.Hero.Apply(new { type = "choice.resolve", choiceId = pair.Id, optionId = second, seq = searched.Seq, requestId = Guid.NewGuid().ToString() }, token);
            Assert.Contains(HeroZone(searched).Cards, card => card.Id == second);
        }
        var drawn = Assert.Single(HeroZone(searched).Cards, card => card.Supply == true);
        Assert.Equal(drawn.DefId, Assert.Single(searched.Log.SelectMany(l => l.Changes ?? []),
            c => c.FromZoneId == "supply-deck" && c.Kind == "cardMove").CardId);
        Assert.Equal(scout.Id, searched.Groups.Single(group => group.Id == searched.Activation!.GroupId).CompanionOfFigureId);
        Assert.Equal("scout", drawn.HeroId);
        Assert.DoesNotContain(searched.Zones.Single(zone => zone.Id == "p2-hero-hero-2").Cards, card => card.Supply == true);
        Assert.Equal(1, searched.Activation!.ActionsLeft);
        Assert.Equal(start.Tokens, searched.Tokens);
        Assert.Equal(0, game.SavedBoard().ClaimedSupplyCrates);
        Assert.Equal([firstCrate.Id], game.SavedBoard().Interaction.SearchedSupplyCrateIds);
        Assert.Contains(HeroZone(await game.Officer.View(view => view.Seq == searched.Seq && view.Action.Choice is null, token)).Cards,
            card => card.Supply == true);

        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(2, undone.Activation!.ActionsLeft);
        AssertHiddenDeck(undone, 2);
        Assert.Empty(game.SavedBoard().Interaction.SearchedSupplyCrateIds);
        if (chooseSupply)
            return;
        var moved = await game.Hero.Apply(new
        {
            type = "figure.move", figureId = undone.Activation.FigureId, x = firstCrate.X - 1, firstCrate.Y, reason = "布置桌面"
        }, token);
        Assert.Equal(2, moved.Activation!.ActionsLeft);

        var replayed = await game.Hero.Apply(search, token);
        Assert.Null(replayed.Action.Choice);
        AssertHiddenDeck(replayed, 1);
        Assert.DoesNotContain(replayed.Action.Available, item => item.Type == "effect.activate" && item.Enabled);
        Assert.False((await game.Hero.Do(search, token)).Ok);
        Assert.Equal(1, game.SavedBoard().Activation!.ActionsLeft);
    }

    [Fact]
    public async Task BeforeDrawReplacementLetsTheHeroChooseFromTheTopCardsAndUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"travel-kit","name":"旅行包","deck":"补给","side":"p2"}"""));
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] =
                JsonNode.Parse("""["field-kit","travel-kit","field-kit"]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"replace-supply","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"triggered","timing":["interact.beforeSupplyDraw"],"operations":[
                    {"type":"replaceSupplyDraw","count":3,"cardDefIds":["travel-kit"],"prompt":"选择补给牌"}]}]
                """);
        });
        var scout = Hero(start, "scout");
        var crate = start.Tokens[0];
        var originalDeck = game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards.ToArray();

        await game.Hero.Apply(new { type = "figure.move", figureId = scout.Id, x = crate.X, y = crate.Y, reason = "布置互动桌面" }, token);
        await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        var waiting = await game.Hero.Apply(new { type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id } }, token);
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Equal("effect", choice.Kind);
        Assert.Equal(["travel-kit"], choice.Options!.Select(option => option.Id));
        AssertHiddenDeck(waiting, 3);

        var officer = await game.Officer.View(view => view.Action.Choice is not null, token);
        Assert.Null(officer.Action.Choice!.Id);
        Assert.Null(officer.Action.Choice.Options);
        Assert.Equal(0, officer.Action.Choice.OptionCount);
        var restored = await game.ReconnectHero();
        var result = await game.Hero.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = "travel-kit",
            seq = restored.Seq, requestId = Guid.NewGuid().ToString()
        }, token);

        var selected = Assert.Single(HeroZone(result).Cards, card => card.Supply == true);
        var expected = Assert.Single(originalDeck, card => card.DefId == "travel-kit");
        Assert.Equal(expected.Id, selected.Id);
        Assert.Equal("scout", selected.HeroId);
        AssertHiddenDeck(result, 2);
        Assert.Equal(originalDeck.Where(card => card.Id != selected.Id).Select(card => card.Id).Order().ToArray(),
            game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards.Select(card => card.Id).Order().ToArray());
        var publicResult = await game.Officer.View(view => view.Seq == result.Seq && view.Action.Choice is null, token);
        Assert.Contains(HeroZone(publicResult).Cards, card => card.Supply == true);
        Assert.Contains(publicResult.Log, entry => entry.Text.Contains("旅行包"));
        Assert.Single(result.Log.SelectMany(l => l.Changes ?? []),
            c => c.FromZoneId == "supply-deck" && c.Event == "shuffle");
        Assert.DoesNotContain(publicResult.Log.SelectMany(l => l.Changes ?? []), c => c.Event == "shuffle");
        Assert.Equal(1, game.SavedBoard().ClaimedSupplyCrates);

        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Tokens, item => item.Id == crate.Id);
        Assert.DoesNotContain(HeroZone(undone).Cards, card => card.Supply == true);
        Assert.Equal(originalDeck, game.SavedBoard().Zones.Single(zone => zone.Id == "supply-deck").Cards);
    }

    [Fact]
    public async Task BeforeDrawReplacementWithoutMatchingCardUsesTheDefaultDraw()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"travel-kit","name":"旅行包","deck":"补给","side":"p2"}"""));
            package["effects"] = JsonNode.Parse("""
                [{"id":"replace-supply","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-3"},
                  "mode":"triggered","timing":["interact.beforeSupplyDraw"],"operations":[
                    {"type":"replaceSupplyDraw","cardDefIds":["travel-kit"],"prompt":"选择补给牌"}]}]
                """);
        });
        var crate = start.Tokens[0];
        var scout = Hero(start, "scout");
        await game.Activate(start);
        var result = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = crate.Id, figureId = scout.Id }, token);

        Assert.Null(result.Action.Choice);
        Assert.Equal("field-kit", Assert.Single(HeroZone(result).Cards, card => card.Supply == true).DefId);
        AssertHiddenDeck(result, 0);
        Assert.Equal(1, game.SavedBoard().ClaimedSupplyCrates);
    }

    [Fact]
    public async Task SupplyDrawResponseAfterRestartDiscardsOnlyTheCurrentSupplyCard()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"travel-kit","name":"行路包","deck":"补给","side":"p2"}"""));
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = JsonNode.Parse("""["field-kit","travel-kit"]""");
            package["scenarios"]![0]!["script"]!["setup"]!["trackers"] = JsonNode.Parse(
                """[{"id":"scrap","name":"弃置记录","value":0}]""");
            package["effects"] = JsonNode.Parse("""
                [{"id":"intercept-supply","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                  "mode":"activated","timing":["interact.supplyDraw"],"operations":[{"type":"discardSupplyDraw"}]},
                 {"id":"count","schemaVersion":1,"source":{"kind":"mission","ref":"first"},"mode":"triggered","timing":["card.discard"],
                  "operations":[{"type":"resource","target":"p2","resourceId":"scrap","delta":1}]}]
                """);
        });
        var scout = Hero(start, "scout");
        var claim = new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id };
        await game.Activate(start);
        var first = await game.Hero.Apply(claim, token);
        var firstCard = Assert.Single(HeroZone(first).Cards, card => card.Supply == true);
        var reminder = Assert.IsType<JsonObject>(Assert.Single(await game.ActiveChoices(game.Officer.PlayerId)));
        Assert.Equal(2, reminder.Count);
        var campaign = await game.Load();
        Assert.Equal((string?)campaign["id"], (string?)reminder["campaignId"]);
        Assert.Equal((string?)campaign["activeRoomId"], (string?)reminder["roomId"]);
        Assert.Empty(await game.ActiveChoices(game.Hero.PlayerId));
        Assert.Empty(await game.ActiveChoices(Guid.NewGuid().ToString()));
        Assert.Empty(await game.ActiveChoices(null));
        var skipped = await Respond(first, "@skip");
        Assert.Equal(first.Seq, skipped.Seq);
        Assert.Empty(await game.ActiveChoices(game.Officer.PlayerId));
        var second = await game.Hero.Apply(claim with { tokenId = start.Tokens[1].Id }, token);
        var secondCard = Assert.Single(HeroZone(second).Cards, card => card.Supply == true && card.Id != firstCard.Id);
        var restored = await game.ReconnectHero();
        Assert.Equal(second.Seq, restored.Seq);
        Assert.True(JsonNode.DeepEquals(reminder, Assert.Single(await game.ActiveChoices(game.Officer.PlayerId))));
        Assert.Empty(await game.ActiveChoices(game.Hero.PlayerId));
        Assert.Single(restored.Story!.SupplyCrates!.Opened);
        var pending = SupplyChange(restored, second.Seq);
        Assert.Equal(secondCard.DefId, pending.CardId);
        Assert.Null(pending.Used);
        Assert.DoesNotContain(game.OfficerStart!.Log.Where(l => l.Seq == second.Seq).SelectMany(l => l.Changes ?? []),
            change => change.Kind == "supply");
        var response = await Respond(restored, "activate");
        Assert.Contains(response.Zones.SelectMany(zone => zone.Cards), card => card.Id == secondCard.Id);
        var resolved = await game.Hero.View(view => view.Seq == response.Seq && view.Action.Choice is null, token);

        Assert.True(SupplyChange(resolved, second.Seq).Used);
        Assert.False(SupplyChange(resolved, first.Seq).Used);
        Assert.Equal([false, true], resolved.Story!.SupplyCrates!.Opened.Select(item => item.Used));
        Assert.Equal(firstCard, Assert.Single(HeroZone(resolved).Cards, card => card.Supply == true));
        Assert.Equal(secondCard, Assert.Single(resolved.Zones.Single(zone => zone.Id == "p2-discard").Cards));
        Assert.Equal(1, resolved.Trackers.Single(tracker => tracker.Id == "scrap").Value);
        Assert.Equal(2, game.SavedBoard().ClaimedSupplyCrates);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.False(Assert.Single(undone.Story!.SupplyCrates!.Opened).Used);
        Assert.Equal(firstCard, Assert.Single(HeroZone(undone).Cards, card => card.Supply == true));
        Assert.Empty(undone.Zones.Single(zone => zone.Id == "p2-discard").Cards);
        AssertHiddenDeck(undone, 1);
        Assert.Empty(await game.ActiveChoices(game.Officer.PlayerId));
        await game.Hero.Apply(claim with { tokenId = start.Tokens[1].Id }, token);
        Assert.Single(await game.ActiveChoices(game.Officer.PlayerId));
        await game.Archive();
        Assert.Empty(await game.ActiveChoices(game.Officer.PlayerId));

        async Task<TableView> Respond(TableView heroView, string option)
        {
            var officerView = await game.Officer.View(view => view.Seq == heroView.Seq && view.Action.Choice?.Kind == "effect", token);
            Assert.Equal(HeroZone(heroView).Cards.Where(c => c.Supply == true), HeroZone(officerView).Cards.Where(c => c.Supply == true));
            return await game.Officer.Apply(new
            {
                type = "choice.resolve", choiceId = officerView.Action.Choice!.Id, optionId = option,
                seq = officerView.Seq, requestId = Guid.NewGuid().ToString()
            }, token);
        }
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task HeldSupplyExtendsObjectInteractionUntilDiscard(int distance, bool inRange)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["cards"]!.AsArray().Last()!["supplyBonus"] = JsonNode.Parse("""{"objectRange":2}""");
            package["storybooks"]![0]!["preparation"]!["supply"]!["cardIds"] = new JsonArray("field-kit", "field-kit");
        });
        var scout = Hero(start, "scout");
        var crate = start.Tokens[1];
        await game.Activate(start);
        var held = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id
        }, token);
        var kit = Assert.Single(HeroZone(held).Cards, card => card.Supply == true);
        await game.Hero.Apply(new
        {
            type = "figure.move", figureId = scout.Id, x = crate.X - distance, crate.Y, reason = "布置互动桌面"
        }, token);
        var interact = new { type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id } };
        if (inRange)
        {
            var result = await game.Hero.Apply(interact, token);
            Assert.DoesNotContain(result.Tokens, item => item.Id == crate.Id);
            await game.Hero.Apply(new { type = "undo" }, token);
        }
        else
            Assert.False((await game.Hero.Do(interact, token)).Ok);
        await game.Hero.Apply(new { type = "card.move", cardId = kit.Id, toZoneId = "p2-discard" }, token);
        Assert.False((await game.Hero.Do(interact, token)).Ok);
    }

    private static void ConfigureWoundedSupply(JsonObject package)
    {
        var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!;
        unit["strain"] = 3;
        unit["speed"] = 5;
        unit["wounded"] = JsonNode.Parse("""{"health":7,"speed":2,"strain":3}""");
        package["cards"]!.AsArray().Last()!["supplyBonus"] =
            JsonNode.Parse("""{"woundedSpeed":2,"woundedEndurance":1}""");
    }

    [Fact]
    public async Task SupplyStatsApplyOnlyOnTheWoundedFaceOfTheHolder()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: ConfigureWoundedSupply);
        var figureId = Hero(start, "scout").Id;
        await game.Activate(start);
        var held = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId }, token);
        Assert.Equal(5, Hero(held, "scout").Speed);
        var pay = new { type = "figure.strain", figureId, amount = 4, mode = "pay" };
        Assert.False((await game.Hero.Do(pay, token)).Ok);
        await game.Hero.Apply(new { type = "figure.adjust", figureId, damage = 20 }, token);
        await game.Hero.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        var restored = await game.ReconnectHero();
        Assert.Equal(4, Hero(restored, "scout").Speed);
        Assert.Equal(4, Hero(await game.Hero.Apply(pay, token), "scout").Strain);
        await game.Hero.Apply(new { type = "undo" }, token);
        var kit = Assert.Single(HeroZone(restored).Cards, card => card.Supply == true);
        var discarded = await game.Hero.Apply(new { type = "card.move", cardId = kit.Id, toZoneId = "p2-discard" }, token);
        Assert.Equal(2, Hero(discarded, "scout").Speed);
        Assert.False((await game.Hero.Do(pay, token)).Ok);
    }

    // 规则参考手册第 23 页。负伤后只弃掉超过当前耐力的疲劳。
    [Theory]
    [InlineData("none", 3)]
    [InlineData("supply", 4)]
    [InlineData("effect", 4)]
    public async Task WoundingKeepsStrainUpToTheEnduranceAfterBonuses(string bonus, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var unit = package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p2-unit-3")!;
            unit["strain"] = 4;
            unit["wounded"] = JsonNode.Parse("""{"health":7,"strain":3}""");
            if (bonus == "supply")
                package["cards"]!.AsArray().Last()!["supplyBonus"] = JsonNode.Parse("""{"woundedEndurance":1}""");
            if (bonus == "effect")
                package["effects"] = JsonNode.Parse("""
                    [{"id":"drill-endurance","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                      "mode":"triggered","timing":["mission.start"],"operations":[
                        {"type":"modifyStat","stat":"strain","delta":1,"target":{"kind":"self"},"duration":{"type":"task"}}]}]
                    """);
        });
        var figureId = Hero(start, "scout").Id;
        await game.Activate(start);
        await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId }, token);
        await game.Hero.Apply(new { type = "figure.strain", figureId, amount = 4, mode = "pay" }, token);
        await game.Hero.Apply(new { type = "figure.adjust", figureId, damage = 20 }, token);
        var wounded = await game.Hero.Apply(new { type = "figure.defeatConfirm", figureId }, token);
        Assert.True(Hero(wounded, "scout").IsWounded);
        Assert.Equal(expected, Hero(wounded, "scout").Strain);
        Assert.Equal(expected, Hero(wounded, "scout").Endurance);
        Assert.False((await game.Hero.Do(new { type = "figure.strain", figureId, amount = 1, mode = "pay" }, token)).Ok);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.False(Hero(undone, "scout").IsWounded);
        Assert.Equal(4, Hero(undone, "scout").Strain);
    }

    [Fact]
    public async Task ReconMarkerOnCrateMakesTheHeroInteractionFree()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var opened = await game.Open(markCrate: true);
        var crate = opened.Tokens[0];
        var scout = Hero(opened, "scout");
        await game.Hero.Apply(new
        {
            type = "figure.move", figureId = scout.Id, x = crate.X, y = crate.Y, reason = "布置互动桌面"
        }, token);

        var active = await game.Hero.Apply(new { type = "activation.start", groupId = scout.GroupId }, token);
        Assert.Equal(1, Assert.Single(active.Tokens.Single(item => item.Id == crate.Id).Markers!).Count);
        var claimed = await game.Hero.Apply(new
        {
            type = "interact", figureId = scout.Id, target = new { kind = "token", id = crate.Id }
        }, token);

        Assert.Equal(2, claimed.Action.ActionsLeft);
        Assert.DoesNotContain(claimed.Tokens, item => item.Id == crate.Id);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DepletingHeroCardRemovesOnlyItsHealthAndFinishesSupplySearch(bool activated, bool lethal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var opened = await game.Open(customize: package =>
        {
            var card = package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "hero-start")!;
            card["preparation"]!["heroMods"] = new JsonObject { ["health"] = 2 };
            package["effects"] = JsonNode.Parse("""
                [{"id":"draw-kit","nameZh":"领取补给","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":0,"exhaustForTask":true},
                  "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  "operations":[{"type":"chooseSupplyCard","target":{"kind":"self"},"cardDefIds":["field-kit"],"prompt":"选择补给牌"}]}]
                """);
        });
        var hero = Hero(opened, "scout");
        var limit = hero.Health!.Value - 2;
        await game.Hero.Apply(new { type = "figure.adjust", figureId = hero.Id, damage = lethal ? limit : limit - 1 }, token);
        var active = await game.Hero.Apply(new { type = "activation.start", groupId = hero.GroupId }, token);
        Assert.False(Hero(active, "scout").IsWounded);
        var source = Assert.Single(HeroZone(active).Cards, c => c.DefId == "hero-start");
        var used = activated
            ? await game.Hero.Apply(new { type = "effect.activate",
                effectId = active.Action.Available.Single(a => a.Label == "领取补给").Id }, token)
            : await game.Hero.Apply(new { type = "card.exhaust", cardId = source.Id, forTask = true }, token);
        Assert.Equal(lethal, Hero(used, "scout").IsWounded);
        if (!lethal)
            Assert.Equal(limit, Hero(used, "scout").Health);
        if (activated)
        {
            var choice = Assert.IsType<ChoiceView>(used.Action.Choice);
            Assert.Equal("field-kit", Assert.Single(choice.Options!).Id);
            used = await game.Hero.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = "field-kit",
                seq = used.Seq, requestId = Guid.NewGuid().ToString()
            }, token);
        }
        Assert.Equal(activated, HeroZone(used).Cards.Any(c => c.Supply == true));
        Assert.Equal(activated, used.Log.SelectMany(l => l.Changes ?? [])
            .Any(c => c.FromZoneId == "supply-deck" && c.CardId == "field-kit"));
        Assert.True(Assert.Single(HeroZone(used).Cards, c => c.Id == source.Id).ExhaustedForTask);
        var undone = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.False(Hero(undone, "scout").IsWounded);
        Assert.Equal(hero.Health, Hero(undone, "scout").Health);
        Assert.DoesNotContain(HeroZone(undone).Cards, c => c.Supply == true);
    }

    [Fact]
    public async Task TaskExhaustionSurvivesRestartAndCanBeUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var opened = await game.Open();
        var card = Assert.Single(HeroZone(opened).Cards, item => item.DefId == "hero-start");
        var exhaust = new { type = "card.exhaust", cardId = card.Id, forTask = true };

        Assert.False((await game.Officer.Do(exhaust, token)).Ok);
        var used = await game.Hero.Apply(exhaust, token);
        Assert.True(Assert.Single(HeroZone(used).Cards, item => item.Id == card.Id).ExhaustedForTask);
        Assert.Equal("这张牌本任务已耗用", (await game.Hero.Do(exhaust, token)).Error);
        var restarted = await game.ReconnectHero();
        Assert.Equal(used.Seq, restarted.Seq);
        Assert.True(Assert.Single(HeroZone(restarted).Cards, item => item.Id == card.Id).ExhaustedForTask);
        Assert.Equal("这张牌本任务已耗用", (await game.Hero.Do(exhaust, token)).Error);
        Assert.Equal("这张牌本任务已耗用", (await game.Hero.Do(new
        {
            type = "card.setExhausted", cardId = card.Id, exhausted = false
        }, token)).Error);

        var restored = await game.Hero.Apply(new { type = "undo" }, token);
        Assert.Equal(restarted.Seq + 1, restored.Seq);
        Assert.False(Assert.Single(HeroZone(restored).Cards, item => item.Id == card.Id).ExhaustedForTask);
        Assert.True((await game.Hero.Do(exhaust, token)).Ok);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissionEndClearsTaskExhaustionAndUndoRestoresIt(bool configured)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var opened = await game.Open(configured);
        var card = Assert.Single(HeroZone(opened).Cards, item => item.DefId == "hero-start");
        var exhaust = new { type = "card.exhaust", cardId = card.Id, forTask = true };

        await game.Hero.Apply(exhaust, token);
        Assert.Contains(card.Id, game.SavedBoard().Interaction.ExhaustedCardIds);

        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        Assert.NotNull(ended.Story!.Result);
        Assert.Empty(game.SavedBoard().Interaction.ExhaustedCardIds);
        var restarted = await game.ReconnectHero();
        Assert.Equal(ended.Seq, restarted.Seq);
        Assert.Empty(game.SavedBoard().Interaction.ExhaustedCardIds);

        await game.Officer.Apply(new { type = "undo" }, token);
        Assert.Contains(card.Id, game.SavedBoard().Interaction.ExhaustedCardIds);
        Assert.Equal("这张牌本任务已耗用", (await game.Hero.Do(exhaust, token)).Error);
    }

    [Fact]
    public async Task HeroActivationLeavesSupplyCardsExhausted()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        var hero = Hero(start, "scout");
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = hero.Id
        }, token);
        var cards = HeroZone(claimed).Cards;
        var supply = Assert.Single(cards, card => card.Supply == true);
        await game.Hero.Apply(new { type = "round.end" }, token);
        await game.Officer.Apply(new { type = "round.statusDone" }, token);
        var item = Assert.Single(cards, card => card.DefId == "hero-start");
        await game.Hero.Apply(new { type = "card.setExhausted", cardId = supply.Id, exhausted = true }, token);
        await game.Hero.Apply(new { type = "card.setExhausted", cardId = item.Id, exhausted = true }, token);

        var activated = await game.Hero.Apply(new { type = "activation.start", groupId = hero.GroupId }, token);
        Assert.True(Assert.Single(HeroZone(activated).Cards, card => card.Id == supply.Id).Exhausted);
        Assert.False(Assert.Single(HeroZone(activated).Cards, card => card.Id == item.Id).Exhausted);
    }

    [Fact]
    public async Task SettlementReturnsUnusedSupplyOnExistingLine()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        var claim = new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id };
        await game.Activate(start);
        var claimed = await game.Hero.Apply(claim, token);
        var card = Assert.Single(HeroZone(claimed).Cards, item => item.Supply == true);

        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var settled = await game.Hero.Apply(new
        {
            type = "campaign.settle", campaignVersion = ended.CampaignVersion!.Value,
            sides = ended.Story!.Result!.RewardPreview!.Sides
        }, token);
        var row = Assert.Single(settled.Log, x => x.Text.Contains("1 张没用的补给归还"));
        var returned = Assert.Single(row.Changes!, c => c.Kind == "cardMove" && c.CardId == card.DefId);
        Assert.Equal(HeroZone(claimed).Id, returned.FromZoneId);
        Assert.Equal("supply-deck", returned.ToZoneId);
        Assert.Equal(1, returned.Amount);
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData(0, 0)]
    [InlineData(125, 125)]
    public async Task SettlementPostsEditableCrateCreditsOnceAndReturnsUsedCard(int? overrideAmount, int finalAmount)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        var claim = new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id };
        await game.Activate(start);
        var claimed = await game.Hero.Apply(claim, token);
        var card = Assert.Single(HeroZone(claimed).Cards, item => item.Supply == true);
        await game.Hero.Apply(new { type = "card.removeInstance", cardId = card.Id }, token);

        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var preview = ended.Story!.Result!.RewardPreview!;
        var grant = Assert.Single(preview.ResourceGrants!, row => row.Editable);
        Assert.Equal(("supply-crates", "credits", "p2", 50, "物资箱"), (grant.Id, grant.Resource, grant.Seat, grant.Amount, grant.Label));
        Assert.Equal(1, grant.CrateCount);
        Assert.Equal(325, Credits(preview.Sides));
        Assert.Contains(preview.Calculations!, line => line.Text.Contains("物资箱 1 个 × 每箱 50 信用点 = 50"));
        var version = ended.CampaignVersion!.Value;
        var invalid = await game.Hero.Do(new
        {
            type = "campaign.settle", campaignVersion = version, sides = preview.Sides,
            resourceAmounts = new[] { new { grantId = grant.Id, amount = -1 } }
        }, token);
        Assert.False(invalid.Ok);
        Assert.Equal(75, SavedCredits(await game.Load()));

        var settlement = new
        {
            type = "campaign.settle", campaignVersion = version, sides = preview.Sides,
            resourceAmounts = overrideAmount is { } amount ? new[] { new { grantId = grant.Id, amount } } : null
        };
        var settled = await game.Hero.Apply(settlement, token);
        AssertHiddenDeck(settled, 1);
        Assert.All(settled.Zones, zone => Assert.DoesNotContain(zone.Cards, item => item.Supply == true));
        Assert.False((await game.Hero.Do(settlement with { campaignVersion = settled.CampaignVersion!.Value }, token)).Ok);
        var saved = await game.Load();
        Assert.Equal(275 + finalAmount, SavedCredits(saved));
        Assert.DoesNotContain(saved["ownedCards"]!.AsArray(), item => (string?)item!["cardDefId"] == "field-kit");
        var task = Assert.Single(saved["tasks"]!.AsArray())!;
        var savedGrant = Assert.Single(task["rewardPreview"]!["resourceGrants"]!.AsArray(), row => (string?)row!["id"] == grant.Id);
        Assert.Equal(finalAmount, (int)savedGrant!["amount"]!);
        Assert.Single(settled.Log, entry => entry.Text.Contains($"信用点 75 → {275 + finalAmount}"));
        var calculations = task["rewardPreview"]!["calculations"]!.AsArray();
        Assert.Equal(overrideAmount.HasValue, calculations.Any(line => ((string?)line!["text"])?.Contains("调整「物资箱」奖励") == true));
        Assert.Equal(1, (int)savedGrant!["crateCount"]!);
    }

    [Fact]
    public async Task UnconfiguredBookKeepsManualClaimAndNormalCredits()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        await game.Open(configured: false);
        var start = await game.ReconnectHero();
        Assert.DoesNotContain(start.Zones, zone => zone.Id == "supply-deck");
        Assert.All(start.Groups, group => Assert.Null(group.HeroId));
        var crate = start.Tokens[0].Id;
        Assert.False((await game.Hero.Do(new
        {
            type = "token.claimSupply", tokenId = crate, figureId = start.Figures.First(figure => figure.Owner == "p2").Id
        }, token)).Ok);
        await game.Hero.Apply(new { type = "token.remove", tokenId = crate, reason = "claimed" }, token);
        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var preview = ended.Story!.Result!.RewardPreview!;
        Assert.DoesNotContain(preview.ResourceGrants!, row => row.Editable);
        Assert.Equal(275, Credits(preview.Sides));
        await game.Hero.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion, sides = preview.Sides }, token);
        Assert.Equal(275, SavedCredits(await game.Load()));
    }

    [Fact]
    public async Task UndoBeforeEndingProducesZeroEditableCrateCredits()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        await game.Activate(start);
        await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id }, token);
        await game.Hero.Apply(new { type = "undo" }, token);
        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var preview = ended.Story!.Result!.RewardPreview!;
        var grant = Assert.Single(preview.ResourceGrants!, row => row.Editable);
        Assert.Equal(0, grant.Amount);
        Assert.Equal(0, grant.CrateCount);
        Assert.Equal(275, Credits(preview.Sides));
    }

    private static JsonNode HeroMarkerEffects() =>
        JsonNode.Parse("""
            [{"id":"issue","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
              "mode":"triggered","timing":["mission.start"],"operations":[
                {"type":"forEachTarget","limit":256,"target":{"kind":"playerChoice","objectKind":"hero"},
                 "operations":[{"type":"changeMarker","markerId":"permit","delta":1,
                   "target":{"kind":"context","objectKind":"hero","selector":"iteration.target"}}]}]},
             {"id":"replace","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
              "mode":"triggered","timing":["figure.defeated"],"recordDefeatAtMissionEnd":true,"orderBy":"controller",
              "conditions":{"type":"markerCount","markerId":"permit","ref":"defeat.figure","operator":"gt","value":0},
              "operations":[
                {"type":"if","condition":{"type":"compare","ref":"defeat.kind","operator":"eq","value":"wounded"},
                 "then":[{"type":"changeMarker","markerId":"permit","delta":-1,
                   "target":{"kind":"context","objectKind":"hero","selector":"defeat.figure",
                     "includeWithdrawn":true,"includeIncapacitated":true}}]},
                {"type":"if","condition":{"type":"markerCount","markerId":"permit","operator":"eq","value":0,
                   "target":{"kind":"playerChoice","objectKind":"hero","includeWithdrawn":true,"includeIncapacitated":true}},
                 "then":[{"type":"forEachTarget","limit":256,
                   "target":{"kind":"playerChoice","objectKind":"hero","includeWithdrawn":true,"includeIncapacitated":true},
                   "operations":[{"type":"changeMarker","markerId":"permit","delta":1,
                     "target":{"kind":"context","objectKind":"hero","selector":"iteration.target",
                       "includeWithdrawn":true,"includeIncapacitated":true}}]}]}]}]
            """)!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalWoundCannotAddABranchOrIssueAnotherMarker(bool extraBranch)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await CampaignPreparationTests.PreparationPackage(http);
        var effects = HeroMarkerEffects();
        var refill = effects[1]!["operations"]![1]!;
        if (extraBranch)
            refill["else"] = refill["then"]!.DeepClone();
        else
            refill["then"]![0]!["operations"]![0]!["markerId"] = "other";
        package["effects"] = effects;
        using var response = await StoryDataTests.Import(http, package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("recordDefeatAtMissionEnd", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FinalWoundDiscardsOneMarkerAndRefillsOnlyWhenEmpty(bool woundBoth)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["storybooks"]![0]!["flow"]!["steps"]![0]!.AsObject().Remove("preparationAfter");
            package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "class-start")!["preparation"] =
                new JsonObject { ["persistentHeroMarker"] = "permit" };
            var script = package["scenarios"]![0]!["script"]!;
            foreach (var id in new[] { "first-hit", "last-hit" })
                script["events"]!.AsArray().Add(JsonNode.Parse($$"""
                    {"id":"{{id}}","name":"落石","mode":"manual","when":{"type":"manual"},"hint":{"text":"结算落石"},
                     "actions":[{"type":"figure.adjust","chooseSeat":"p1","selector":{"heroes":true},"damage":20}]}
                    """));
            var result = script["results"]![0]!;
            result.AsObject().Remove("mode");
            result["when"] = JsonNode.Parse("""
                {"type":"figure","selector":{"heroes":true},"state":"wounded"}
                """);
            if (woundBoth)
                result["when"]!["selector"]!["match"] = "all";
            package["effects"] = HeroMarkerEffects();
        });

        static int Permits(TableView view, string id) =>
            Hero(view, id).Markers?.SingleOrDefault(m => m.Id == "permit")?.Count ?? 0;
        Assert.Equal(1, Permits(start, "scout"));
        Assert.Equal(1, Permits(start, "hero-2"));
        async Task<TableView> Hit(string eventId, string heroId)
        {
            var pending = await game.Officer.Apply(new { type = "story.trigger", eventId }, token);
            return await game.Officer.Apply(new
            {
                type = "choice.resolve", choiceId = pending.Action.Choice!.Id,
                optionId = Hero(start, heroId).Id, pending.Seq, requestId = Guid.NewGuid()
            }, token);
        }

        if (woundBoth)
        {
            var first = await Hit("first-hit", "hero-2");
            Assert.True(Hero(first, "hero-2").IsWounded);
            Assert.Null(first.Story!.Result);
            Assert.Equal(0, Permits(first, "hero-2"));
        }
        var ended = await Hit("last-hit", "scout");
        Assert.NotNull(ended.Story!.Result);
        Assert.True(Hero(ended, "scout").IsWounded);
        Assert.Equal(woundBoth ? 1 : 0, Permits(ended, "scout"));
        Assert.Equal(1, Permits(ended, "hero-2"));

        var undone = await game.Officer.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Story!.Result);
        Assert.False(Hero(undone, "scout").IsWounded);
        Assert.Equal(1, Permits(undone, "scout"));
        Assert.Equal(woundBoth ? 0 : 1, Permits(undone, "hero-2"));
        ended = await Hit("last-hit", "scout");
        await game.Hero.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion,
            sides = ended.Story!.Result!.RewardPreview!.Sides }, token);
        await game.ReconnectHero();
        // 发放效果只在第一关，下一关完全依靠战役存档。
        var next = await game.OpenNext();
        Assert.Equal(woundBoth ? 1 : 0, Permits(next, "scout"));
        Assert.Equal(1, Permits(next, "hero-2"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task NextMissionRestoresOnlyConfiguredHeroMarkersBeforeOpeningEffects(bool persist, bool spendAll)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["storybooks"]![0]!["flow"]!["steps"]![0]!.AsObject().Remove("preparationAfter");
            if (persist)
                package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "class-start")!["preparation"] =
                    new JsonObject { ["persistentHeroMarker"] = "permit" };
            package["effects"] = JsonNode.Parse("""
                [{"id":"issue","schemaVersion":1,"source":{"kind":"card","ref":"class-start"},
                  "mode":"triggered","timing":["mission.start"],
                  "conditions":{"type":"markerCount","markerId":"permit","operator":"eq","value":0,
                    "target":{"kind":"playerChoice","objectKind":"hero","includeWithdrawn":true,"includeIncapacitated":true}},
                  "operations":[{"type":"forEachTarget","limit":256,
                    "target":{"kind":"playerChoice","objectKind":"hero","includeWithdrawn":true,"includeIncapacitated":true},
                    "operations":[{"type":"changeMarker","markerId":"permit","label":"通行证","delta":2,
                      "target":{"kind":"context","objectKind":"hero","selector":"iteration.target"}}]}]},
                 {"id":"use-permit","schemaVersion":1,"source":{"kind":"card","ref":"hero-start"},
                  "mode":"triggered","timing":["activation.start"],
                  "conditions":{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  "operations":[{"type":"changeMarker","markerId":"permit","label":"通行证","delta":-2,"target":{"kind":"self"}},
                    {"type":"changeMarker","markerId":"route","label":"路线","delta":1,"target":{"kind":"self"}}]}]
                """);
            if (spendAll)
            {
                var issue = package["effects"]![0]!["operations"]![0]!.DeepClone();
                issue["operations"]![0]!["delta"] = -2;
                package["effects"]![1]!["operations"]![0] = issue;
            }
        });
        static int Permits(TableView view, string id) =>
            Hero(view, id).Markers?.SingleOrDefault(m => m.Id == "permit")?.Count ?? 0;
        Assert.Equal(2, Permits(start, "scout"));
        var spent = await game.Hero.Apply(new { type = "activation.start", groupId = Hero(start, "scout").GroupId }, token);
        Assert.Equal(0, Permits(spent, "scout"));
        Assert.Equal(spendAll ? 0 : 2, Permits(spent, "hero-2"));
        Assert.Contains(Hero(spent, "scout").Markers!, m => m.Id == "route");
        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        await game.Hero.Apply(new { type = "campaign.settle", campaignVersion = ended.CampaignVersion,
            sides = ended.Story!.Result!.RewardPreview!.Sides }, token);
        await game.ReconnectHero();
        var next = await game.OpenNext();
        Assert.NotEqual(Hero(start, "scout").Id, Hero(next, "scout").Id);
        Assert.Equal(persist && !spendAll ? 0 : 2, Permits(next, "scout"));
        Assert.Equal(2, Permits(next, "hero-2"));
        Assert.DoesNotContain(Hero(next, "scout").Markers ?? [], m => m.Id == "route");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CollectedSuppliesStayOutOfDeckAndGrantOneTeamReward(bool extraDraw)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            var book = package["storybooks"]![0]!;
            book["flow"]!["steps"]![0]!.AsObject().Remove("preparationAfter");
            book["preparation"]!["supply"] = JsonNode.Parse("""
                {"cardIds":["field-kit","small-kit"],"creditsPerCrate":50,
                 "collection":{"cardIds":["small-kit","field-kit"],"rewardCardDefId":"team-kit"}}
                """);
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"small-kit","name":"小工具","deck":"补给","side":"p2"}"""));
            package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"team-kit","name":"团队工具","deck":"奖励","side":"p2"}"""));
            if (extraDraw)
            {
                var effects = new JsonArray();
                foreach (var id in new[] { "field-kit", "small-kit" })
                    effects.Add(JsonNode.Parse($$$"""
                        {"id":"extra-{{{id}}}","schemaVersion":1,"source":{"kind":"card","ref":"{{{id}}}"},
                         "mode":"triggered","timing":["interact.supplyDraw","card.draw"],"visibility":"owner",
                         "conditions":{"type":"any","any":[
                           {"type":"compare","ref":"source.isDrawnSupply","operator":"eq","value":true},
                           {"type":"compare","ref":"source.card","operator":"eq","value":{"ref":"card.id"}}]},
                         "operations":[{"type":"draw","deck":"supply-deck","count":1,"ifAvailable":true,
                           "visibility":"owner","destination":"source.cardZone"}]}
                        """));
                package["effects"] = effects;
            }
        });
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        Assert.Equal(extraDraw ? 2 : 1, HeroZone(claimed).Cards.Count(c => c.Supply == true));
        await game.Hero.Apply(new { type = "undo" }, token);
        await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        var restored = await game.ReconnectHero();
        var first = await Settle(restored, extraDraw);
        AssertHiddenDeck(first, extraDraw ? 0 : 1);
        var next = await game.OpenNext();
        AssertHiddenDeck(next, extraDraw ? 0 : 1);
        if (!extraDraw)
        {
            var retained = Assert.Single(HeroZone(next).Cards, c => c.Supply == true);
            Assert.Contains(retained, HeroZone(game.OfficerStart!).Cards);
            Assert.Equal(Assert.Single(HeroZone(claimed).Cards, c => c.Supply == true).DefId, retained.DefId);
            await game.Activate(next, "hero-2");
            await game.Hero.Apply(new
            {
                type = "token.claimSupply", tokenId = next.Tokens[0].Id, figureId = Hero(next, "hero-2").Id
            }, token);
        }
        else
            Assert.DoesNotContain(HeroZone(next).Cards, c => c.Supply == true);
        var ended = await game.Officer.Apply(new { type = "story.end", resultId = "done" }, token);
        AssertHiddenDeck(await Settle(ended, !extraDraw), 0);
        Assert.Single((await game.Load())["ownedCards"]!.AsArray(), c => (string?)c!["cardDefId"] == "team-kit");

        async Task<TableView> Settle(TableView view, bool grant)
        {
            var preview = view.Story!.Result!.RewardPreview!;
            Assert.Equal(grant ? 1 : 0, preview.CardGrants?.Count(c => c.CardDefId == "team-kit") ?? 0);
            var settle = new { type = "campaign.settle", campaignVersion = view.CampaignVersion, sides = preview.Sides };
            var result = await game.Hero.Apply(settle, token);
            Assert.False((await game.Hero.Do(settle, token)).Ok);
            return result;
        }
    }

    private static ZoneView HeroZone(TableView view) => view.Zones.Single(zone => zone.Id == "p2-hero-scout");

    private static FigureView Hero(TableView view, string heroId) =>
        view.Figures.Single(figure => figure.GroupId == view.Groups.Single(group => group.HeroId == heroId).Id);

    private static void AssertHiddenDeck(TableView view, int count)
    {
        var deck = view.Zones.Single(zone => zone.Id == "supply-deck");
        Assert.Equal("none", deck.Visibility);
        Assert.Null(deck.Owner);
        Assert.Equal(count, deck.Count);
        Assert.Equal(count, deck.Cards.Length);
        Assert.All(deck.Cards, card =>
        {
            Assert.Null(card.DefId);
            Assert.False(card.FaceUp);
            Assert.False(card.ExhaustedForTask);
            Assert.Null(card.Fallback);
        });
    }

    private static LogChange SupplyChange(TableView view, long seq)
    {
        var line = Assert.Single(view.Log, entry => entry.Seq == seq && entry.Changes?.Any(c => c.Kind == "supply") == true);
        var claim = Assert.Single(line.Changes!, c => c.Kind == "supply");
        Assert.Equal("supply-deck", claim.FromZoneId);
        var removal = Assert.Single(line.Changes!, c => c.Kind == "token.remove");
        Assert.True(claim.Order > removal.Order);
        return claim;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task LastActionKeepsTheRevealedHandAndOpensHistory(int copies)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open(customize: package =>
        {
            package["effects"] = JsonNode.Parse("""
                [{"id":"inspect","schemaVersion":1,"source":{"kind":"card","ref":"field-kit"},
                  "mode":"triggered","visibility":"owner","timing":["interact.supplyDraw"],
                  "conditions":{"type":"compare","ref":"source.isDrawnSupply","operator":"eq","value":true},
                  "operations":[{"type":"showDeploymentRoster"},{"type":"discard","card":"self"}]}]
                """);
            package["units"]!.AsArray().Single(u => (string?)u!["id"] == "p1-unit-3")!["deploymentCopies"] = 2;
        });
        for (var i = 0; i < copies; i++)
            await game.Officer.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, token);
        var scout = Hero(start, "scout");
        foreach (var group in start.Groups)
        {
            var actor = group.Owner == "p1" ? game.Officer : game.Hero;
            var used = group.ActivationTokens - (group.Id == scout.GroupId ? 1 : 0);
            for (var i = group.ActivationsUsed; i < used; i++)
                await actor.Apply(new { type = "group.setActivated", groupId = group.Id, activated = true }, token);
        }
        await game.Activate(start);
        await game.Hero.Apply(new { type = "activation.setActions", actionsLeft = 1, reason = "补记已花的行动" }, token);
        if (scout.Endurance is int limit)
            await game.Hero.Apply(new { type = "figure.adjust", figureId = scout.Id, strain = limit, reason = "补记已付疲劳" }, token);
        var taken = await game.Hero.Apply(new { type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = scout.Id }, token);
        Assert.Equal("status", taken.Phase);
        var change = SupplyChange(taken, taken.Seq);
        Assert.True(change.Used);
        Assert.NotNull(change.Revealed);
        Assert.Equal(Enumerable.Repeat("p1-unit-3", copies), change.Revealed);
        var restored = await game.ReconnectHero();
        Assert.Equal(change.Revealed, SupplyChange(restored, taken.Seq).Revealed);
        Assert.True(Assert.Single(restored.Story!.SupplyCrates!.Opened).Used);
        Assert.Null((await game.Hero.Apply(new { type = "undo" }, token)).Story!.SupplyCrates);
    }

    [Fact]
    public async Task SupplyHistorySurvivesLogRotationAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        await game.Activate(start);
        var claimed = await game.Hero.Apply(new
        {
            type = "token.claimSupply", tokenId = start.Tokens[0].Id, figureId = Hero(start, "scout").Id
        }, token);
        var opened = Assert.Single(claimed.Story!.SupplyCrates!.Opened);
        for (var i = 0; i < 200; i++)
            await game.Officer.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = i % 2 == 0 ? 1 : -1 }, token);
        var restored = await game.ReconnectHero();
        Assert.DoesNotContain(restored.Log, line => line.Seq == claimed.Seq);
        Assert.Equal(opened, Assert.Single(restored.Story!.SupplyCrates!.Opened));
    }

    [Fact]
    public async Task StatusDoesNotAllowInteractionOrClaimWithoutAnActiveFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var game = new SupplyGame(token);
        var start = await game.Open();
        var status = await game.Hero.Apply(new { type = "round.end" }, token);
        var guard = status.Figures.First(f => f.Owner == "p1");
        var scout = Hero(status, "scout");
        foreach (var target in status.Tokens)
        {
            var rejected = await game.Officer.Do(new { type = "token.interact", tokenId = target.Id, figureId = guard.Id }, token);
            Assert.Equal("先让一个单位行动", rejected.Error);
        }
        var crate = start.Tokens[0];
        var claim = await game.Hero.Do(new { type = "token.claimSupply", tokenId = crate.Id, figureId = scout.Id }, token);
        Assert.Equal("先让一个单位行动", claim.Error);
        var reopened = await game.ReconnectHero();
        Assert.Equal(status.Seq, reopened.Seq);
        Assert.Equal(status.Log.Select(l => l.Text), reopened.Log.Select(l => l.Text));
        Assert.Equal(0, game.SavedBoard().ClaimedSupplyCrates);
        AssertHiddenDeck(reopened, 1);
        Assert.Contains(reopened.Tokens, t => t.Id == crate.Id);
        var corrected = await game.Hero.Apply(new { type = "token.remove", tokenId = crate.Id, reason = "claimed" }, token);
        Assert.DoesNotContain(corrected.Tokens, t => t.Id == crate.Id);
    }

    private static double Credits(CampaignSides sides) => sides.P2.Values.Single(value => value.Resource == "credits").Value;

    private static double SavedCredits(JsonObject campaign) => (double)campaign["sides"]!["p2"]!["values"]!.AsArray()
        .Single(row => (string?)row!["resource"] == "credits")!["value"]!;

    private sealed class SupplyGame(CancellationToken token) : IAsyncDisposable
    {
        private readonly TactableApp app = new();
        private HttpClient? http;
        private TactableApp? restarted;
        private string path = "";
        private string roomId = "";
        public TableSession Officer { get; private set; } = null!;
        public TableSession Hero { get; private set; } = null!;
        public TableView? OfficerStart { get; private set; }

        public Task<TableView> Activate(TableView view, string hero = "scout") =>
            Hero.Apply(new { type = "activation.start", groupId = CampaignSupplyTests.Hero(view, hero).GroupId }, token);

        public async Task<TableView> Open(bool configured = true, bool markCrate = false, Action<JsonObject>? customize = null)
        {
            Officer = new TableSession(app);
            Hero = new TableSession(app);
            http = app.CreateClient();
            http.DefaultRequestHeaders.Add("X-Player-Id", Officer.PlayerId);
            var package = await CampaignPreparationTests.PreparationPackage(http);
            if (configured)
            {
                package["tokens"]![0]!["kind"] = "crate";
                package["cards"]!.AsArray().Add(JsonNode.Parse("""{"id":"field-kit","name":"急修包","deck":"补给","side":"p2"}"""));
                package["storybooks"]![0]!["preparation"]!["supply"] =
                    JsonNode.Parse("""{"cardIds":["field-kit"],"creditsPerCrate":50}""");
            }
            if (markCrate)
                package["effects"] = JsonNode.Parse("""
                    [{"id":"mark-token","schemaVersion":1,"source":{"kind":"mission","ref":"first"},
                      "mode":"triggered","timing":["mission.start"],"operations":[
                        {"type":"changeMarker","markerId":"recon","label":"侦察标记","delta":1,
                         "target":{"kind":"context","selector":"mission.token.crate","objectKind":"token"}}]}]
                    """);
            var scenario = package["scenarios"]![0]!;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"beacon","x":6,"y":2}"""));
            var script = scenario["script"]!;
            script["setup"]!["groups"]![0]!["reserve"] = false;
            script["setup"]!["groups"]![0]!["regionId"] = "depot";
            script["regions"]![0]!["cells"] = JsonNode.Parse("[[1,1],[2,1],[3,1]]");
            script["events"] = JsonNode.Parse("""
                [{"id":"collected","name":"补给入手",
                  "when":{"type":"all","conditions":[
                    {"type":"token","refs":["crate"],"state":"interacted","seat":"p2"},
                    {"type":"token","refs":["crate"],"state":"removed","seat":"p2","reason":"claimed"}]},
                  "actions":[{"type":"tracker.adjust","id":"threat","delta":2}]}]
                """);
            script["results"]![0]!["rewards"] =
                JsonNode.Parse("""[{"seat":"p2","kind":"value","resource":"credits","name":"信用点","amount":200}]""");
            customize?.Invoke(package);
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));

            var empty = new { values = Array.Empty<object>(), items = Array.Empty<object>() };
            using var created = await http.PostAsJsonAsync("/api/campaigns", new
            {
                name = "巡查记账", packageId = "story-test", storybookId = "depot", seat = "p1",
                sides = new { p1 = empty, p2 = empty }, heroes = StoryDataTests.Heroes()
            }, token);
            created.EnsureSuccessStatusCode();
            var id = (string)(await created.Content.ReadFromJsonAsync<JsonObject>(token))!["id"]!;
            path = $"/api/campaigns/{id}";
            using var setup = await http.PostAsJsonAsync($"{path}/preparation/setup",
                new { version = 0, commanderDeckId = "commander", agendaSetIds = new[] { "agenda" } }, token);
            setup.EnsureSuccessStatusCode();
            using var opened = await http.PostAsJsonAsync("/api/rooms",
                new { name = "货运站", mode = "campaign", campaignId = id, missionId = "first", version = 1 }, token);
            opened.EnsureSuccessStatusCode();
            roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
            OfficerStart = await Officer.Connect(roomId, "巡查指挥", token);
            return await Hero.Join(roomId, "运输队", "p2", token);
        }

        public async Task<TableView> OpenNext()
        {
            var save = await Load();
            using var opened = await http!.PostAsJsonAsync("/api/rooms", new
            {
                name = "终局", mode = "campaign", campaignId = (string)save["id"]!,
                missionId = "next", version = (int)save["version"]!
            }, token);
            Assert.True(opened.IsSuccessStatusCode, await opened.Content.ReadAsStringAsync(token));
            roomId = (string)(await opened.Content.ReadFromJsonAsync<JsonObject>(token))!["roomId"]!;
            var hero = Hero.PlayerId;
            var officer = Officer.PlayerId;
            await Hero.DisposeAsync();
            await Officer.DisposeAsync();
            Hero = new TableSession(restarted ?? app, hero);
            Officer = new TableSession(restarted ?? app, officer);
            OfficerStart = await Officer.Connect(roomId, "巡查指挥", token);
            return await Hero.Connect(roomId, "运输队", token);
        }

        public async Task<TableView> ReconnectHero(string? dataPath = null)
        {
            var player = Hero.PlayerId;
            var commander = Officer.PlayerId;
            await Hero.DisposeAsync();
            await Officer.DisposeAsync();
            if (restarted is not null)
                await restarted.DisposeAsync();
            restarted = new TactableApp(dataPath ?? app.DataPath);
            Officer = new TableSession(restarted, commander);
            Hero = new TableSession(restarted, player);
            http?.Dispose();
            http = restarted.CreateClient();
            http.DefaultRequestHeaders.Add("X-Player-Id", Officer.PlayerId);
            OfficerStart = await Officer.Connect(roomId, "巡查指挥", token);
            return await Hero.Connect(roomId, "运输队", token);
        }

        public async Task<JsonObject> Load() => (await http!.GetFromJsonAsync<JsonObject>(path, token))!;

        public async Task<JsonArray> ActiveChoices(string? player)
        {
            using var client = (restarted ?? app).CreateClient();
            if (player is not null)
                client.DefaultRequestHeaders.Add("X-Player-Id", player);
            return (await client.GetFromJsonAsync<JsonArray>("/api/campaigns/active-choices", token))!;
        }

        public async Task Archive()
        {
            using var response = await http!.PostAsync($"/api/rooms/{roomId}/archive", null, token);
            response.EnsureSuccessStatusCode();
        }

        public Database Database => app.Services.GetRequiredService<Database>();
        public RoomStore Store => (restarted ?? app).Services.GetRequiredService<RoomStore>();
        public BoardState SavedBoard() => Store.LoadActive().Single(room => room.RoomId == roomId).Board;

        public async ValueTask DisposeAsync()
        {
            if (Hero is not null)
                await Hero.DisposeAsync();
            if (Officer is not null)
                await Officer.DisposeAsync();
            http?.Dispose();
            if (restarted is not null)
                await restarted.DisposeAsync();
            await app.DisposeAsync();
        }
    }
}

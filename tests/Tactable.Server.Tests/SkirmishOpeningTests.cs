using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class SkirmishOpeningTests
{
    private static CardDef Attachment(string id, int cost, SkirmishAttachmentDef filter, string? required = null) =>
        new(id, id, "upgrade", cost, null, null, null)
        {
            SkirmishUpgrade = new(null, "regular") { Attachment = filter, RequiredUnitId = required }
        };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task PrintedPoolLimitsAreaChoicesAndOpponentSelectsConditionsAfterDamage(int count)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var operations = JsonSerializer.Deserialize<EffectOp[]>("""
            [
              {"type":"chooseTargets","prompt":"选择目标","storeAs":"nearby","maxCount":"printedAttackDice",
               "target":{"kind":"playerChoice","objectKind":"figure","attackTargetRadius":2,"relation":"enemy"}},
              {"type":"forEachTarget","target":{"kind":"context","selector":"nearby","objectKind":"figure"},
               "order":"selection","limit":16,"operations":[{"type":"damage","amount":1,"resolveDamageHooks":true}]},
              {"type":"gainConditions","target":{"kind":"attacker"},"count":{"ref":"nearby.count"},
               "category":"harmful","chooseSeat":"opponent"}
            ]
            """, Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = u.Id == "p2-unit-2" ? 1 : 20,
                Attack = new("melee", ["strike", "strike"]), Defense = ["guard"], Surges = []
            }).ToArray(),
            Conditions = [.. demo.Conditions, new("slow", "迟缓", "#552233") { Category = "harmful" },
                new("weak", "虚弱", "#885533") { Category = "harmful" },
                new("tired", "疲惫", "#445566") { Category = "harmful" }],
            Effects = [new("area", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.AttackAfter], operations)]
        });
        var actor = await game.Group("p1", 1);
        var primary = await game.Group("p2", 1);
        var first = await game.Group("p2", 2);
        var second = await game.Group("p2", 3);
        var distant = await game.Group("p2", 3);
        foreach (var (group, x, y) in new[] { (actor, 1, 1), (primary, 2, 1), (first, 2, 2), (second, 3, 1), (distant, 6, 1) })
            await (group == actor ? game.Red : game.Blue).Apply(
                new { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        var view = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = primary.FigureIds[0] } }, game.Token);
        var choices = view.Action.Choice!.Options!;
        Assert.Equal(4, choices.Length);
        Assert.Contains(choices, o => o.Id == primary.FigureIds[0]);
        Assert.Contains(choices, o => o.Id == first.FigureIds[0] && o.Cell is { X: 2, Y: 2 });
        Assert.Contains(choices, o => o.Id == second.FigureIds[0]);
        if (count > 0)
        {
            view = await game.Choose(game.Red, view, first.FigureIds[0]);
            Assert.DoesNotContain(view.Action.Choice!.Options!, o => o.Id == first.FigureIds[0]);
            Assert.DoesNotContain(view.Figures, f => f.Defeated);
        }
        view = await game.Choose(game.Red, view, count == 2 ? second.FigureIds[0] : "@skip");
        if (count > 0)
        {
            Assert.Null(view.Action.Choice!.Options);
            Assert.True(view.Figures.Single(f => f.GroupId == first.Id).Defeated);
            Assert.Equal(count - 1, view.Figures.Single(f => f.GroupId == second.Id).Damage);
            view = await game.Restart();
            Assert.Equal(3, view.Action.Choice!.Options!.Length);
            view = await game.Choose(game.Blue, view, "slow");
            if (count == 2)
            {
                Assert.DoesNotContain(view.Action.Choice!.Options!, o => o.Id == "slow");
                view = await game.Choose(game.Blue, view, "weak");
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(count, view.Figures.Single(f => f.GroupId == actor.Id).Conditions.Length);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undo.Rolls);
        Assert.All(undo.Figures, f => { Assert.Empty(f.Conditions); Assert.False(f.Defeated); Assert.Equal(0, f.Damage); });
    }

    [Theory]
    [InlineData("old")]
    [InlineData("new")]
    [InlineData("skip")]
    [InlineData("ordinary")]
    [InlineData("opponent")]
    [InlineData("blocked")]
    [InlineData("empty")]
    public async Task DefeatDrawChecksUnitAndDeckBeforeOfferingHandExchange(string mode)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        static EffectOp Op(string json) => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        var effects = new List<EffectDef>
        {
            new("loss", 1, new("unit", mode == "opponent" ? "p2-unit-3" : "p1-unit-3"), "triggered",
                [RuleTiming.ActivationStart], [Op("""{"type":"damage","amount":3,"target":{"kind":"self"}}""")])
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                    """{"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}}""", Database.Json)
            },
            new("exchange", 1, new("card", "kit"), "triggered", [RuleTiming.FigureDefeated],
                [Op("""
                     {"type":"choose","choiceId":"offer","required":false,"prompt":"是否换牌",
                      "source":[{"id":"activate","label":"换牌"}]}
                     """),
                 Op("""
                     {"type":"if","condition":{"type":"compare","ref":"choice.offer","operator":"eq","value":"activate"},
                      "then":[{"type":"drawCommands","count":1},
                        {"type":"chooseMoveCard","zone":"owner.hand","destination":"owner.deck","deck":"command","prompt":"选择手牌"}]}
                     """)])
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                    {"type":"all","all":[
                      {"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":{"ref":"source.seat"}},
                      {"type":"compare","ref":"defeat.figure.unique","operator":"eq","value":true},
                      {"type":"compare","ref":"source.canDrawCommand","operator":"eq","value":true}]}
                    """, Database.Json)
            }
        };
        if (mode == "blocked")
            effects.Add(new("pause", 1, new("card", "kit"), "triggered", [RuleTiming.SkirmishSetupComplete],
                [Op("""{"type":"preventCommandDraw"}""")]));
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with { Health = 3, Unique = mode != "ordinary" }).ToArray(),
            Cards = [.. demo.Cards, new("kit", "补给", "upgrade", 0, null, null, null) { SkirmishUpgrade = new(null, "regular") }],
            Effects = effects.ToArray()
        });
        var team = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = team.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 6, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, game.Token);
        if (mode != "empty")
            foreach (var id in new[] { "p1-card-02", "p1-card-03" })
                await game.Red.Apply(new { type = "card.add", defId = id, zoneId = "p1-deck" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        if (mode == "opponent")
        {
            await game.Red.Apply(new { type = "activation.start", groupId = team.Id }, game.Token);
            await game.Red.Apply(new { type = "activation.end" }, game.Token);
        }
        var actor = mode == "opponent" ? game.Blue : game.Red;
        var lost = mode == "opponent" ? enemy : team;
        var view = await actor.Apply(new { type = "activation.start", groupId = lost.Id }, game.Token);
        Assert.Contains(view.Figures, f => f.Id == lost.FigureIds[0] && f.Defeated);
        if (mode is "old" or "new")
        {
            // 同一批次的两次待选共用序号，对手看不到待选编号。
            await game.Blue.View(v => v.Seq == view.Seq && v.Action.Choice is not null, game.Token);
            var hand = await game.Choose(game.Red, view, "activate");
            var other = await game.Blue.View(v => v.Seq == hand.Seq, game.Token);
            Assert.Equal(2, other.Zones.Single(z => z.Id == "p1-hand").Count);
            Assert.Null(other.Action.Choice!.Options);
            Assert.All(other.Zones.Single(z => z.Id == "p1-hand").Cards, c => Assert.Null(c.DefId));
            var cards = hand.Zones.Single(z => z.Id == "p1-hand").Cards;
            Assert.Equal(2, hand.Action.Choice!.Options!.Length);
            var returned = cards.Single(c => (c.DefId == "p1-card-01") == (mode == "old"));
            view = await game.Choose(game.Red, hand, returned.Id);
            Assert.DoesNotContain(view.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.Id == returned.Id);
        }
        else if (mode == "skip")
            view = await game.Choose(game.Red, view, "@skip");
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode == "empty" ? 0 : 2, view.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(mode == "opponent" ? null : mode == "old" ? "p1-card-02" : "p1-card-01", Assert.Single(view.Zones.Single(z => z.Id == "p1-hand").Cards).DefId);
        var undo = await actor.Apply(new { type = "undo" }, game.Token);
        Assert.DoesNotContain(undo.Figures, f => f.Defeated);
        Assert.Equal(1, undo.Zones.Single(z => z.Id == "p1-hand").Count);
    }

    private static CardDef DelayedKit() =>
        Attachment("kit", 1, new(Unique: false, Massive: false) { DeployAfterSpentGroups = 3 });

    [Fact]
    public async Task DelayedDeploymentReservesBeforeBothSidesPlaceAndSkipsTheEntireGroup()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.JoinStandard(demo with { Cards = [.. demo.Cards, DelayedKit()] });
        var first = await game.Group("p1", 3);
        var reserve = await game.Group("p1", 2);
        var other = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var start = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var zone = await game.Pending(game.Red, await game.Choose(game.Blue, start, "p1"));
        var select = await game.Choose(game.Red, zone, "p1");
        Assert.Equal([first.Id, reserve.Id], select.Action.Choice!.Options!.Select(o => o.Id));
        Assert.All(select.Figures, f => Assert.Null(f.X));
        var cell = await game.Choose(game.Red, select, reserve.Id);
        Assert.Equal(first.FigureIds[0], cell.Action.Choice!.Placement!.FigureId);
        var blue = await game.Pending(game.Blue, await game.Choose(game.Red, cell, "0,3"));
        Assert.Equal(other.FigureIds[0], blue.Action.Choice!.Placement!.FigureId);
        var done = await game.Choose(game.Blue, blue, "11,3");
        Assert.True(done.Groups.Single(g => g.Id == reserve.Id).SetAside);
        Assert.All(done.Figures.Where(f => f.GroupId == reserve.Id), f => Assert.Null(f.X));
        Assert.Equal(reserve.Id, done.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId);
        Assert.False((await game.Red.Do(new { type = "figure.move", figureId = reserve.FigureIds[0], x = 1, y = 3 }, game.Token)).Ok);
        var undo = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(cell.Action.Choice.Id, (await game.Pending(game.Red, undo)).Action.Choice?.Id);
        Assert.True(undo.Groups.Single(g => g.Id == reserve.Id).SetAside);
        undo = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.DoesNotContain(undo.Groups, g => g.SetAside);
        Assert.All(undo.Figures, f => Assert.Null(f.X));
    }

    [Fact]
    public async Task SetAsideGroupDoesNotPreventEliminationOrCountAsDefeated()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with { Cards = [.. demo.Cards, DelayedKit()] });
        var reserve = await game.Group("p1", 2);
        var guard = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = guard.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 6, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var end = await game.Red.Apply(new { type = "figure.defeat", figureId = guard.FigureIds[0] }, game.Token);
        Assert.Equal("p2", end.SkirmishResult?.Winner);
        Assert.True(end.Groups.Single(g => g.Id == reserve.Id).SetAside);
        Assert.All(end.Figures.Where(f => f.GroupId == reserve.Id), f => Assert.False(f.Defeated));
    }

    [Theory]
    [InlineData(1, 3, "p1")]
    [InlineData(2, 2, "p1")]
    [InlineData(2, 3, "p1")]
    [InlineData(2, 3, "p2")]
    public async Task DelayedDeploymentUsesOpponentGroupEndAndCountsSpentOrDefeatedOnce(int round, int spent, string zone)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with { Cards = [.. demo.Cards, DelayedKit()] });
        var reserve = await game.Group("p1", 2);
        var team = new[] { await game.Group("p1", 3), await game.Group("p1", 3), await game.Group("p1", 3) };
        var enemy = await game.Group("p2", 2);
        for (var i = 0; i < team.Length; i++)
            await game.Red.Apply(new { type = "figure.move", figureId = team[i].FigureIds[0], x = i, y = 1 }, game.Token);
        for (var i = 0; i < 2; i++)
            await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[i], x = 6 + i, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        if (round == 2)
            await game.Red.Apply(new { type = "round.end" }, game.Token);
        await game.Red.Apply(new { type = "figure.defeat", figureId = team[0].FigureIds[0] }, game.Token);
        foreach (var group in team[1..spent])
            await game.Red.Apply(new { type = "group.setActivated", groupId = group.Id, activated = true }, game.Token);
        await game.Blue.Apply(new { type = "activation.start", groupId = enemy.Id, figureId = enemy.FigureIds[0] }, game.Token);
        var between = await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        Assert.Null(between.Action.Choice);
        await game.Blue.Apply(new { type = "activation.figure", figureId = enemy.FigureIds[1] }, game.Token);
        var end = await game.Blue.Apply(new { type = "activation.end" }, game.Token);
        if (round == 1 || spent < 3)
        {
            Assert.Null(end.Action.Choice);
            Assert.True(end.Groups.Single(g => g.Id == reserve.Id).SetAside);
            return;
        }
        Assert.Null(end.Action.Choice!.Options);
        var ask = await game.Pending(game.Red, end);
        var member = await game.Choose(game.Red, ask, zone);
        var cell = await game.Choose(game.Red, member, reserve.FigureIds[1]);
        var selected = cell.Action.Choice!.Options!.First();
        Assert.NotNull(selected.Cell);
        Assert.Equal(zone == "p1", selected.Cell.Value.X < 2);
        var second = await game.Choose(game.Red, cell, selected.Id);
        Assert.Equal(reserve.FigureIds[0], second.Action.Choice!.Placement!.FigureId);
        var restart = await game.Restart();
        var restored = await game.Pending(game.Red, restart);
        var done = await game.Choose(game.Red, restored, restored.Action.Choice!.Options!.First().Id);
        Assert.False(done.Groups.Single(g => g.Id == reserve.Id).SetAside);
        Assert.All(done.Figures.Where(f => f.GroupId == reserve.Id), f => Assert.NotNull(f.X));
        Assert.Equal("p1", done.ActivationTurn);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(restored.Action.Choice.Id, undo.Action.Choice?.Id);
        Assert.NotNull(undo.Figures.Single(f => f.Id == reserve.FigureIds[1]).X);
        undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(cell.Action.Choice.Id, undo.Action.Choice?.Id);
        undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.True(undo.Groups.Single(g => g.Id == reserve.Id).SetAside);
        Assert.All(undo.Figures.Where(f => f.GroupId == reserve.Id), f => Assert.Null(f.X));
        Assert.Equal(enemy.Id, undo.Activation!.GroupId);
    }

    [Theory]
    [InlineData("match", 3, 12)]
    [InlineData("absent", 2, 13)]
    [InlineData("partial", 0, 14)]
    [InlineData("manual", 1, 15)]
    [InlineData("ordinary", 3, 12)]
    public async Task AttachedOpeningCommandRevealsOnlyTheSelectedNameBeforeDrawing(string mode, int hand, int deck)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var searchId = mode == "absent" ? "p2-card-15" : "p1-card-15";
        var kit = Attachment("kit", 1, new() { OpeningCommandId = searchId });
        var package = demo with { Cards = [.. demo.Cards.Select(c => c.Id == searchId ? c with { NameZh = "整备" } : c), kit] };
        await game.Join(package);
        var team = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = team.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 6, y = 1 }, game.Token);
        if (mode != "ordinary")
            await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        if (mode == "manual")
            await game.Red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, game.Token);
        for (var i = mode == "partial" ? 2 : 1; i <= 15; i++)
            await game.Red.Apply(new { type = "card.add", defId = $"p1-card-{i:00}", zoneId = "p1-deck" }, game.Token);
        var done = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var other = await game.Blue.View(v => v.Seq == done.Seq, game.Token);
        static ZoneView Zone(TableView view, string kind) => view.Zones.Single(z => z.Id == $"p1-{kind}");
        Assert.Equal(hand, Zone(done, "hand").Count);
        Assert.Equal(deck, Zone(done, "deck").Count);
        Assert.Equal(hand, Zone(other, "hand").Count);
        Assert.Equal(hand, Zone(other, "hand").Cards.Length);
        Assert.All(Zone(other, "hand").Cards, c => Assert.Null(c.DefId));
        Assert.Equal(mode == "match", other.Log.Any(e => e.Text.Contains("展示指令牌「整备」")));
        if (mode == "match")
        {
            var selected = Assert.Single(Zone(done, "hand").Cards, c => c.DefId == searchId);
            var reveal = Assert.Single(other.Log.SelectMany(l => l.Changes ?? []), c => c.Kind == "reveal");
            Assert.Equal(searchId, reveal.CardId);
            Assert.NotEqual(selected.Id, reveal.CardId);
            Assert.NotNull(reveal.RevealId);
            Assert.True(reveal.Order > 0);
            Assert.Equal("hand", reveal.Destination);
            Assert.Null(reveal.Revealed);
            Assert.Contains(done.Log, e => e.Text.Contains("抽取 2 张指令牌"));
        }
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(mode == "manual" ? 1 : 0, Zone(undone, "hand").Count);
        Assert.Equal(mode == "partial" ? 14 : 15, Zone(undone, "deck").Count);
    }

    [Fact]
    public async Task OpeningCommandMustReferenceACommandDefinition()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var kit = Attachment("kit", 1, new() { OpeningCommandId = "kit" });
        var error = Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(demo with { Cards = [.. demo.Cards, kit] }));
        Assert.Contains("开场检索目标", error.Message);
    }

    [Theory]
    [InlineData("chain")]
    [InlineData("transfer")]
    [InlineData("skip")]
    [InlineData("unavailable")]
    [InlineData("default")]
    public async Task LastDefeatCanTransferAnUpgradeToAnEligibleGroupAndUndoTheScore(string mode)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var eligible = mode != "unavailable";
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = mode == "chain" && u.Id == "p1-unit-3" ? 1 : 3, Cost = 4,
                Tags = u.Id == "p1-unit-1" || eligible && u.Id == "p1-unit-3" ? ["line"] : ["other"]
            }).ToArray(),
            Cards = [.. demo.Cards, Attachment("kit", 1, new(["line"]) { TransferOnDefeat = mode != "default" })],
            Effects = [
                new("load", 1, new("card", "kit") { GroupAttachment = "attached" }, "triggered", [RuleTiming.GroupAttached],
                    [JsonSerializer.Deserialize<EffectOp>("""{"type":"damage","amount":1,"target":{"kind":"self"}}""", Database.Json)!]),
                new("overload", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.ActivationStart],
                    [JsonSerializer.Deserialize<EffectOp>("""{"type":"damage","amount":3,"target":{"kind":"self"}}""", Database.Json)!])
            ]
        });
        var team = await game.Group("p1", 1);
        var ally = await game.Group("p1", 3);
        var other = await game.Group("p1", 2);
        var enemy = await game.Group("p2", 1);
        var x = 0;
        foreach (var group in new[] { team, ally, other })
            await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = x++, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 6, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        var setup = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        if (eligible)
            await game.Choose(game.Red, setup, team.Id);
        static int Score(TableView view) => view.Trackers.Single(t => t.Id == "vp-p2").Value;
        static string? Target(TableView view) => view.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId;
        var done = await game.Red.Apply(new { type = "activation.start", groupId = team.Id }, game.Token);
        if (mode is "transfer" or "skip" or "chain")
        {
            Assert.Equal([ally.Id, "@skip"], done.Action.Choice!.Options!.Select(o => o.Id));
            Assert.Equal(0, Score(done));
            done = await game.Choose(game.Red, done, mode == "skip" ? "@skip" : ally.Id);
        }
        Assert.Null(done.Action.Choice);
        Assert.Equal(mode == "chain" ? 10 : 5, Score(done));
        Assert.Equal(mode == "chain", done.Figures.Single(f => f.GroupId == ally.Id).Defeated);
        Assert.Equal(mode == "transfer" ? ally.Id : null, Target(done));
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(team.Id, Target(undo));
        Assert.Equal(0, Score(undo));
        Assert.False(undo.Figures.Single(f => f.GroupId == team.Id).Defeated);
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public async Task AttachedBlastBeforeDefeatUsesEachOccupiedCellAndHitsOnlyOnce(bool whole, bool pay, int farDamage)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        static EffectOp Op(string json) => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        var fromAll = whole ? ",\"wholeFootprint\":true" : "";
        var blast = Op($$"""
            {"type":"blast","target":{"kind":"context","selector":"defeat.figure"},"radius":1,
             "amount":{"ref":"burst.damage"},"includeCenter":true,"excludeRef":"source.figure"{{fromAll}}}
            """);
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = u.Id == "p1-unit-1" ? new(2, 1) : new(1, 1),
                Figures = u.Id == "p1-unit-1" ? 2 : 1, Health = 5
            }).ToArray(),
            Dice = demo.Dice.Select(d => d with { Faces = d.Faces.Select(face => face with { Damage = 1 }).ToArray() }).ToArray(),
            Tokens = demo.Tokens.Select(t => t with { Attackable = new(5) }).ToArray(),
            Cards = [.. demo.Cards, Attachment("kit", 1, new())],
            Effects = [
                new("overload", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.ActivationStart],
                    [Op("""{"type":"damage","amount":5,"target":{"kind":"self"} }""")])
                {
                    Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
                },
                new("release", 1, new("card", "kit") { GroupAttachment = "attached" }, "triggered",
                    [RuleTiming.FigureBeforeDefeat],
                    [Op("""{"type":"roll","dice":["strike"],"storeAs":"burst","visibility":"all"}"""), blast])
                {
                    Cost = new(null, 0) { ExhaustForTask = true, Optional = true },
                    Conditions = new("compare") { Ref = "defeat.fromDamage", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(true) }
                }
            ]
        });
        var team = await game.Group("p1", 1);
        var near = await game.Group("p2", 1);
        var far = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = team.FigureIds[0], x = 2, y = 2 }, game.Token);
        await game.Red.Apply(new { type = "figure.move", figureId = team.FigureIds[1], x = 6, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = near.FigureIds[0], x = 2, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = far.FigureIds[0], x = 4, y = 2 }, game.Token);
        await game.Red.Apply(new { type = "token.place", defId = "beacon", x = 3, y = 2 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var choice = await game.Red.Apply(new { type = "activation.start", groupId = team.Id, figureId = team.FigureIds[0] }, game.Token);
        var done = await game.Choose(game.Red, choice, pay ? "pay" : "@skip");
        Assert.Equal(pay ? 1 : 0, done.Rolls.Count);
        Assert.Equal(pay ? 1 : 0, done.Figures.Single(f => f.GroupId == near.Id).Damage);
        Assert.Equal(farDamage, done.Figures.Single(f => f.GroupId == far.Id).Damage);
        Assert.Equal(pay ? 1 : 0, done.Tokens.Single(t => t.DefId == "beacon").Damage);
        Assert.True(done.Figures.Single(f => f.Id == team.FigureIds[0]).Defeated);
        Assert.Equal(pay, done.Zones.Single(z => z.Id == "p1-play").Cards.Single().ExhaustedForTask);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undo.Rolls);
        Assert.All(undo.Figures, f => Assert.Equal(0, f.Damage));
        Assert.False(undo.Zones.Single(z => z.Id == "p1-play").Cards.Single().ExhaustedForTask);
    }

    [Theory]
    [InlineData("exhaust", 2, 1, 0)]
    [InlineData("exhaust", 0, 1, 1)]
    [InlineData("exhaust", 2, 2, 0)]
    [InlineData("@skip", 1, 2, 1)]
    [InlineData("other", 1, 1, 1)]
    [InlineData("again", 2, 1, 1)]
    public async Task AttachedGroupCanReplaceEnemyStrainOnceBeforeDeckPrevention(string mode, int hand, int amount, int damage)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var strain = JsonSerializer.Deserialize<EffectOp>(
            $$"""{"type":"strain","target":{"kind":"adjacent","relation":"enemy","objectKind":"figure"},"amount":{{amount}}}""",
            Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = 8, Strain = null,
                Tags = u.Id == "p1-unit-1" ? ["line"] : []
            }).ToArray(),
            Cards = [.. demo.Cards, Attachment("kit", 1, new(["line"]) { ReplaceEnemyStrainWithDiscard = true })],
            Effects = [new("pressure", 1, new("unit", mode == "other" ? "p1-unit-3" : "p1-unit-1"),
                "triggered", [RuleTiming.ActivationStart], mode == "again" ? [strain, strain] : [strain])]
        });
        var attached = await game.Group("p1", 1);
        var actor = mode == "other" ? await game.Group("p1", 3) : attached;
        var enemy = await game.Group("p2", 1);
        if (mode == "other")
            await game.Red.Apply(new { type = "figure.move", figureId = attached.FigureIds[0], x = 3, y = 3 }, game.Token);
        await game.Red.Apply(new { type = "figure.move", figureId = actor.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 2, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        for (var i = 1; i <= hand; i++)
            await game.Blue.Apply(new { type = "card.add", defId = $"p2-card-0{i}", zoneId = "p2-hand" }, game.Token);
        if (amount == 2)
            await game.Blue.Apply(new { type = "card.add", defId = "p2-card-03", zoneId = "p2-deck" }, game.Token);
        var view = await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        if (mode != "other")
            view = await game.Choose(game.Red, view, mode == "again" ? "exhaust" : mode);
        CardView[] Cards(TableView v, string zone) => v.Zones.Single(z => z.Id == zone).Cards;
        var used = mode is "exhaust" or "again";
        var discarded = used && hand > 0 ? 1 : 0;
        if (amount == 2)
        {
            Assert.Null(view.Action.Choice!.Options);
            var restored = await game.Restart();
            Assert.Equal(discarded, Cards(restored, "p2-discard").Length);
            view = await game.Choose(game.Blue, restored, "1");
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(used, Assert.Single(Cards(view, "p1-play")).Exhausted);
        Assert.Equal(discarded + (amount == 2 ? 1 : 0), Cards(view, "p2-discard").Length);
        Assert.Equal(damage, view.Figures.Single(f => f.Id == enemy.FigureIds[0]).Damage);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.False(Assert.Single(Cards(undo, "p1-play")).Exhausted);
        Assert.Empty(Cards(undo, "p2-discard"));
        var blue = await game.Blue.View(v => v.Seq == undo.Seq, game.Token);
        Assert.Equal(hand, Cards(blue, "p2-hand").Length);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public async Task AttachmentQualifiesEachMemberForCommandsButCountsTheGroupOnce(int cost, int member)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = u.Id == "p1-unit-3" ? 2 : 1 }).ToArray(),
            Cards = [.. demo.Cards.Select(c => c.Id switch
            {
                "p1-card-01" => c with { Cost = cost, CommandUser = new(null, null, ["scout"]) },
                "p1-card-02" => c with { CommandCancel = new(false, null, "scout") },
                _ => c
            }), Attachment("kit", 1, new() { GrantedTags = ["scout"] })]
        });
        var group = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 1);
        for (var i = 0; i < 2; i++)
            await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[i], x = 1, y = i + 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 3, y = 1 }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, game.Token);
        var ready = await game.Red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, game.Token);
        var hand = ready.Zones.Single(z => z.Id == "p1-hand").Cards;
        var played = await game.Red.Apply(new { type = "card.playCommands",
            plays = new[] { new { cardId = hand[0].Id, figureId = group.FigureIds[member] } } }, game.Token);
        if (cost == 1)
            Assert.Contains(played.Action.Choice!.Options!, option => option.Id == hand[1].Id);
        else
            Assert.Null(played.Action.Choice);
    }

    [Theory]
    [InlineData(true, "guard")]
    [InlineData(true, "@skip")]
    [InlineData(true, "choose")]
    [InlineData(false, null)]
    public async Task AttachmentGrantsTagsAndDefenseChoiceOnlyToItsGroup(bool attached, string? selection)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var swap = JsonSerializer.Deserialize<EffectOp>(selection == "choose"
            ? """{"type":"replaceDie","pool":"defense","chooseFrom":"required","chooseTo":true,"differentFrom":true}"""
            : """{"type":"replaceDie","pool":"defense","chooseFrom":"optional","to":"other"}""", Database.Json)!;
        var bonus = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":1}""", Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Tags = ["line"], Size = new(1, 1), Figures = 1, Health = 10,
                Attack = new("melee", ["strike"]), Defense = ["guard", "guard"], Surges = []
            }).ToArray(),
            Dice = [.. demo.Dice, demo.Dice.Single(d => d.Id == "guard") with { Id = "other" }],
            Cards = [.. demo.Cards, Attachment("kit", 1, new(["line"]) { GrantedTags = ["scout"] })],
            Effects = [
                new("swap", 1, new("card", "kit") { GroupAttachment = "attached" }, "triggered",
                    [selection == "choose" ? RuleTiming.AttackDicePool : RuleTiming.AttackDeclare], [swap])
                {
                    Conditions = new("compare") { Ref = "source.figure", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(new { @ref = "attack.target" }) }
                },
                new("bonus", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.AttackResolve], [bonus])
                    { Conditions = new("tag") { Ref = "attack.target", Tag = "scout" } }
            ]
        });
        var actor = await game.Group("p1", 1);
        var first = await game.Group("p2", 3);
        var second = await game.Group("p2", 3);
        foreach (var (group, x, y) in new[] { (actor, 1, 1), (first, 2, 1), (second, 1, 2) })
            await (group == actor ? game.Red : game.Blue).Apply(new
                { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        await game.Blue.Apply(new { type = "card.add", defId = "kit", zoneId = "p2-play" }, game.Token);
        var opening = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Choose(game.Blue, await game.Pending(game.Blue, opening), first.Id);
        await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        var view = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = (attached ? first : second).FigureIds[0] } }, game.Token);
        if (selection is not null)
        {
            var choice = await game.Pending(game.Blue, view);
            Assert.Empty(choice.Rolls);
            view = await game.Choose(game.Blue, choice, selection == "choose" ? "guard" : selection);
            if (selection == "choose")
            {
                Assert.Equal("other", Assert.Single(view.Action.Choice!.Options!).Id);
                view = await game.Choose(game.Blue, view, "other");
            }
        }
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(attached ? 1 : 0, roll.Modifiers.Accuracy);
        Assert.Equal(["strike"], roll.Dice.Where(d => d.Pool == "attack").Select(d => d.DieId));
        Assert.Equal([selection is "guard" or "choose" ? "other" : "guard", "guard"],
            roll.Dice.Where(d => d.Pool == "defense").Select(d => d.DieId));
    }

    [Theory]
    [InlineData("self", "general", 0)]
    [InlineData("ally", "general", 1)]
    [InlineData("ally", "attack", 1)]
    public async Task InsertedAttackChecksTheOriginalActivation(string target, string kind, int damage)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var attack = JsonSerializer.Deserialize<EffectOp>(
            $$"""{"type":"insertAction","target":{"kind":"{{target}}","objectKind":"figure"},"actionKind":"{{kind}}"}""",
            Database.Json)!;
        var boost = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""", Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = 10, Attack = new("melee", ["strike"]),
                Defense = [], Surges = []
            }).ToArray(),
            Effects = [
                new("order", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.ActivationStart], [attack]),
                new("extra", 1, new("unit", target == "self" ? "p1-unit-1" : "p1-unit-3"), "triggered",
                    [RuleTiming.AttackResolve], [boost])
                {
                    Conditions = new("compare") { Ref = "source.inOwnActivation", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(false) }
                }
            ]
        });
        var actor = await game.Group("p1", 1);
        var ally = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 1);
        foreach (var (g, x, y) in new[] { (actor, 1, 1), (ally, 2, 2), (enemy, 2, 1) })
            await (g == enemy ? game.Blue : game.Red).Apply(new
                { type = "figure.move", figureId = g.FigureIds[0], x, y }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var prompt = await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        var done = await game.Choose(game.Red, prompt, "attack");
        Assert.Equal(damage, Assert.Single(done.Rolls).Modifiers.Damage);
        Assert.Equal(2, done.Action.ActionsLeft);
        Assert.Empty((await game.Red.Apply(new { type = "undo" }, game.Token)).Rolls);
    }

    [Theory]
    [InlineData("adjacent", true, true, 4, true, true)]
    [InlineData("range", true, true, 4, true, true)]
    [InlineData("range", false, true, 4, false, false)]
    [InlineData("adjacent", true, false, 4, false, false)]
    [InlineData("range", true, true, 5, false, false)]
    [InlineData("range", true, false, 3, true, false)]
    [InlineData("self", false, true, 4, true, false)]
    [InlineData("range", true, true, 4, true, true, "speed")]
    [InlineData("range", true, true, 4, true, false, "fixed")]
    [InlineData("range", true, true, 4, true, false, "spaces")]
    public async Task InsertedMoveUsesSeparateSourceAndRecipientUpgrades(string kind, bool extend,
        bool equipped, int row, bool offered, bool bonus, string path = "insert")
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var target = kind == "self" ? new TargetSpec("self") : new TargetSpec(kind)
        {
            ObjectKind = "figure", Relation = "ally", Range = kind == "range" ? 2 : null, UseAttachmentRange = extend
        };
        var destination = new TargetSpec("playerChoice") { ObjectKind = "space" };
        object operation = path switch
        {
            "speed" => new { type = "move", target, destination },
            "fixed" => new { type = "move", target, destination, points = 1 },
            "spaces" => new { type = "move", target, destination, mode = "voluntarySpaces", points = 1 },
            _ => new { type = "insertAction", target, actionKind = "move", points = 1 }
        };
        var move = JsonSerializer.Deserialize<EffectOp>(JsonSerializer.Serialize(operation, Database.Json), Database.Json)!;
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, Attachment("signal", 1, new(["leader"]) { AllyRange = 3 }),
                Attachment("kit", 1, new(["runner"]) { OutsideActivationMoveBonus = 2 })],
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Speed = 1,
                Tags = (u.Id == "p1-unit-1") == (kind == "self") ? ["runner"] : ["leader"]
            }).ToArray(),
            Effects = [new("order", 1, new("unit", "p1-unit-1"), "triggered", [RuleTiming.ActivationStart], [move])
                { Conditions = new("hasTargets") { Target = target } }]
        });
        var actor = await game.Group("p1", 1);
        var runner = await game.Group("p1", 3);
        var enemy = await game.Group("p2", 1);
        foreach (var (g, x, y) in new[] { (actor, 1, 1), (runner, 1, row), (enemy, 8, 1) })
            await (g == enemy ? game.Blue : game.Red).Apply(new
                { type = "figure.move", figureId = g.FigureIds[0], x, y }, game.Token);
        if (equipped)
            foreach (var id in new[] { "signal", "kit" })
                await game.Red.Apply(new { type = "card.add", defId = id, zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        Assert.Equal(offered, view.Action.Choice is not null);
        if (!offered) return;
        var start = kind == "self" ? 1 : row;
        Assert.Equal(bonus, view.Action.Choice!.Options!.Any(o => o.Id == $"cell:1:{start + 3}"));
        var end = start + (bonus ? 3 : 1);
        var done = await game.Choose(game.Red, view, $"cell:1:{end}");
        var idToMove = (kind == "self" ? actor : runner).FigureIds[0];
        Assert.Equal(end, done.Figures.Single(f => f.Id == idToMove).Y);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(start, undo.Figures.Single(f => f.Id == idToMove).Y);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ExclusiveAttachmentReplacesOnlyTheAttachedUnitsSurges(bool attach, bool block)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var kit = Attachment("kit", 1, new() { Surges = [new(1, 0, 2, "穿透")] }, "p1-unit-1");
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, kit],
            Dice = demo.Dice.Select(d => d.Id == "strike" ? d with
                { Faces = Enumerable.Repeat(new DieFace(1, 1, 0, 0, 0, 0, null), 6).ToArray() }
                : d.Id == "guard" ? d with
                { Faces = Enumerable.Repeat(new DieFace(0, 0, 0, 1, 0, 0, null), 6).ToArray() } : d).ToArray(),
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Unique = true, Health = 10, Attack = new("melee", ["strike"]),
                Defense = block ? ["guard"] : [], Surges = [new(1, 2, 0, "加伤")]
            }).ToArray()
        });
        var actor = await game.Group("p1", 1);
        var target = await game.Group("p2", 1);
        await game.Red.Apply(new { type = "figure.move", figureId = actor.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = target.FigureIds[0], x = 2, y = 1 }, game.Token);
        if (attach)
            await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        var attack = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, game.Token);
        var done = attack;
        if (attach && !block)
        {
            Assert.Null(attack.Action.Choice);
            Assert.Contains("剩 1 电，花了也不改变结果", Assert.Single(attack.Rolls).AttackDetails!);
        }
        else
        {
            var option = Assert.Single(attack.Action.Choice!.Options!, o => o.Id != "finish");
            Assert.Contains(attach ? "穿透" : "加伤", option.Label);
            done = await game.Choose(game.Red, attack, option.Id);
        }
        Assert.Equal(attach ? 1 : 3, done.Figures.Single(f => f.Id == target.FigureIds[0]).Damage);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(0, undo.Figures.Single(f => f.Id == target.FigureIds[0]).Damage);
    }

    [Theory]
    [InlineData("none", 2, false)]
    [InlineData("single", 2, true)]
    [InlineData("single", 4, false)]
    [InlineData("multiple", 2, true)]
    [InlineData("multiple", 4, false)]
    public async Task AttachedSupportChecksRangeFromTheGroupMember(string scope, int row, bool offered)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var ally = new TargetSpec("context")
        {
            Selector = "attack.attacker", ObjectKind = "figure", Relation = "ally", Range = 1
        };
        var source = new EffectSource("card", "kit")
        {
            GroupAttachment = "attached",
            AttackScope = scope == "single" ? ally : null,
            AttackScopes = scope == "multiple" ? [ally with { Relation = "enemy" }, ally] : null
        };
        var boost = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":1}""", Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = 10, Attack = new("melee", ["strike"]),
                Defense = [], Surges = [], Tags = u.Id == "p1-unit-3" ? ["support"] : []
            }).ToArray(),
            Cards = [.. demo.Cards, Attachment("kit", 1, new(["support"]))],
            Effects = [new("assist", 1, source, "triggered", [RuleTiming.AttackRoll], [boost])
                { Cost = new(null, 0) { Exhaust = true, Optional = true } }]
        });
        var actor = await game.Group("p1", 1);
        var helper = await game.Group("p1", 3);
        var target = await game.Group("p2", 1);
        foreach (var (group, x, y) in new[] { (actor, 1, 1), (helper, 1, row), (target, 2, 1) })
            await (group == target ? game.Blue : game.Red).Apply(new
                { type = "figure.move", figureId = group.FigureIds[0], x, y }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "activation.start", groupId = actor.Id }, game.Token);
        var attack = await game.Red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, game.Token);
        Assert.Equal(offered, attack.Action.Choice is not null);
        var done = offered ? await game.Choose(game.Red, attack, "pay") : attack;
        Assert.Equal(offered ? 1 : 0, Assert.Single(done.Rolls).Modifiers.Accuracy);
        CardView Kit(TableView view) => view.Zones.Single(z => z.Id == "p1-play").Cards.Single();
        Assert.Equal(offered, Kit(done).Exhausted);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.False(Kit(undo).Exhausted);
        Assert.Empty(undo.Rolls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpeningChecksAllAttachmentSlotsBeforeDrawingAMission(bool conflict)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with { Tags = u.Id.EndsWith("-3") ? ["guard"] : [] }).ToArray(),
            Cards = [.. demo.Cards, Attachment("kit", 1, new(["guard", "scout"])),
                Attachment("armor", 2, new(["guard"]))]
        });
        await game.Group("p1", 3);
        await game.Group("p1", conflict ? 2 : 3);
        await game.Group("p2", 3);
        foreach (var id in new[] { "kit", "armor" })
            await game.Red.Apply(new { type = "card.add", defId = id, zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var result = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        if (conflict)
        {
            Assert.False(result.Ok);
            Assert.Contains("不同部署组", result.Error);
        }
        else
            Assert.True(result.Ok, result.Error);
    }

    [Fact]
    public async Task FreeSetupRejectsUnplacedSecondSideBeforePromptingFirst()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with { Cards = [.. demo.Cards, Attachment("kit", 1, new())] });
        for (var x = 1; x <= 2; x++)
        {
            var group = await game.Group("p1", 3);
            await game.Red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, game.Token);
        }
        var other = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Blue.Apply(new { type = "card.add", defId = "kit", zoneId = "p2-play" }, game.Token);
        var setup = new { type = "skirmish.setupComplete" };
        var rejected = await game.Red.Do(setup, game.Token);
        Assert.False(rejected.Ok);
        Assert.Contains("不同部署组", rejected.Error);
        await game.Blue.Apply(new { type = "figure.move", figureId = other.FigureIds[0], x = 5, y = 1 }, game.Token);
        var prompt = await game.Red.Apply(setup, game.Token);
        Assert.Equal(2, prompt.Action.Choice!.OptionCount);
        var done = await game.Choose(game.Red, prompt, prompt.Action.Choice.Options![0].Id);
        Assert.Null(done.Action.Choice);
        Assert.Equal(other.Id, done.Zones.Single(z => z.Id == "p2-play").Cards.Single().AttachedToGroupId);
    }

    [Fact]
    public async Task DeployedGroupsChooseSupplyAttachmentsBeforeTheOpponentDeploys()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        static CardDef Form(string id) => new(id, id == "scout-form" ? "侦察形态" : "突击形态", "形态", null, null, null, "p1");
        var shapes = new[] { "p1", "p2" }.Select(seat => JsonSerializer.Deserialize<EffectDef>($$"""
            {"id":"{{seat}}-shape","schemaVersion":1,"source":{"kind":"unit","ref":"{{seat}}-unit-3"},"mode":"triggered",
             "timing":["deploy.after","skirmish.setupComplete","round.start"],"operations":[{"type":"chooseGroupAttachment","cardDefIds":["scout-form","raid-form"]}]}
            """, Database.Json)!);
        await game.JoinStandard(demo with { Units = demo.Units.Select(u => u.Id == "p1-unit-3" ? u with { Cost = 1 } : u).ToArray(),
            Cards = [.. demo.Cards, Form("scout-form"), Form("raid-form")], Effects = [.. demo.Effects ?? [], .. shapes] });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var view = await game.Choose(game.Red, await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token), "p1");
        view = await game.Choose(game.Red, await game.Choose(game.Red, view, "p1"), "0,3");

        // 先手摆完就选，对方看不到选项，也还不能摆棋子。中途重启不影响。
        Assert.Equal(new[] { "scout-form", "raid-form", "@skip" }, view.Action.Choice!.Options!.Select(o => o.Id));
        Assert.Null(view.Figures.Single(f => f.Id == blue.FigureIds[0]).X);
        Assert.Null((await game.Restart()).Action.Choice!.Options);
        view = await game.Pending(game.Blue, await game.Choose(game.Red, await game.Pending(game.Red, view), "raid-form"));
        Assert.Equal(blue.FigureIds[0], view.Action.Choice!.Placement!.FigureId);
        view = await game.Choose(game.Blue, view, "11,3");
        // 遭遇战双方各有一份供应，对方选过的牌仍可选。
        Assert.Equal(new[] { "scout-form", "raid-form", "@skip" }, view.Action.Choice!.Options!.Select(o => o.Id));
        Assert.All(view.Zones.Where(z => z.Kind == "hand"), hand => Assert.Equal(0, hand.Count));
        view = await game.Choose(game.Blue, view, "raid-form");
        // 首轮在起手发完后可换一次，后手也可以保留原选择。
        view = await game.Pending(game.Red, view);
        Assert.All(view.Zones.Where(z => z.Kind == "hand"), hand => Assert.Equal(3, hand.Count));
        Assert.Equal(new[] { "scout-form", "@skip" }, view.Action.Choice!.Options!.Select(o => o.Id));
        view = await game.Pending(game.Blue, await game.Choose(game.Red, view, "scout-form"));
        view = await game.Choose(game.Blue, view, "@skip");
        Assert.Null(view.Action.Choice);
        Assert.All(view.Zones.Where(z => z.Kind == "hand"), hand => Assert.Equal(3, hand.Count));
        foreach (var group in new[] { red, blue })
            Assert.Equal((group == red ? "scout-form" : "raid-form", group.Id), view.Zones.Single(z => z.Id == $"{group.Owner}-play").Cards
                .Select(c => (c.DefId, c.AttachedToGroupId)).Single());

        view = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.All(view.Figures, f => Assert.Null(f.X));
        Assert.All(view.Zones.Where(z => z.Kind == "play"), zone => Assert.Empty(zone.Cards));
    }

    [Fact]
    public async Task FirstSeatAttachesBeforeOtherDeploymentAndChoiceSurvivesRestart()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.JoinStandard(demo with { Cards = [.. demo.Cards, Attachment("kit", 1, new())] });
        var first = await game.Group("p1", 3);
        var second = await game.Group("p1", 3);
        var other = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var start = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var zone = await game.Pending(game.Red, await game.Choose(game.Blue, start, "p1"));
        var order = await game.Choose(game.Red, zone, "p1");
        var firstCell = await game.Choose(game.Red, order, first.FigureIds[0]);
        var secondCell = await game.Choose(game.Red, firstCell, "0,3");
        var attach = await game.Choose(game.Red, secondCell, "1,3");
        Assert.Equal(new[] { first.Id, second.Id }, attach.Action.Choice!.Options!.Select(o => o.Id));
        var restored = await game.Restart();
        Assert.Null(restored.Action.Choice!.Options);
        var resumed = await game.Pending(game.Red, restored);
        var next = await game.Pending(game.Blue, await game.Choose(game.Red, resumed, second.Id));
        Assert.Equal(other.FigureIds[0], next.Action.Choice!.Placement!.FigureId);
        var done = await game.Choose(game.Blue, next, "11,3");
        Assert.Equal(second.Id, done.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId);
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Null(undone.Action.Choice!.Id);
        Assert.Equal(secondCell.Action.Choice!.Id, (await game.Pending(game.Red, undone)).Action.Choice?.Id);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == first.FigureIds[0]).X);
        Assert.Null(undone.Figures.Single(f => f.Id == second.FigureIds[0]).X);
        undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(firstCell.Action.Choice!.Id, (await game.Pending(game.Red, undone)).Action.Choice?.Id);
        undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Empty(undone.Zones.Single(z => z.Id == "p1-play").Cards);
        var owner = await game.Red.View(v => v.Seq == undone.Seq, game.Token);
        Assert.Null(owner.Zones.Single(z => z.Id == "p1-play").Cards.Single().AttachedToGroupId);
        Assert.All(undone.Figures, f => Assert.Null(f.X));
    }

    [Fact]
    public async Task AttachmentReservesUniqueTargetAndScoresBothDiscountAndSurchargeOnlyOnLastDefeat()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" ? u with { Unique = true } : u).ToArray(),
            Cards = [.. demo.Cards, Attachment("armor", 2, new()), Attachment("light", -3, new(Unique: true), "p1-unit-3")]
        });
        var leader = await game.Group("p1", 3);
        var team = await game.Group("p1", 1);
        var enemy = await game.Group("p2", 3);
        var x = 0;
        foreach (var id in leader.FigureIds.Concat(team.FigureIds))
            await game.Red.Apply(new { type = "figure.move", figureId = id, x = x++, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 6, y = 1 }, game.Token);
        foreach (var id in new[] { "armor", "light" })
            await game.Red.Apply(new { type = "card.add", defId = id, zoneId = "p1-play" }, game.Token);
        var view = await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        Assert.Null(view.Action.Choice);
        static string? Target(TableView v, string id) =>
            v.Zones.Single(z => z.Id == "p1-play").Cards.Single(c => c.DefId == id).AttachedToGroupId;
        static int Score(TableView v) => v.Trackers.Single(t => t.Id == "vp-p2").Value;
        Assert.Equal(team.Id, Target(view, "armor"));
        Assert.Equal(leader.Id, Target(view, "light"));
        foreach (var id in team.FigureIds[..^1])
        {
            var partial = await game.Red.Apply(new { type = "figure.defeat", figureId = id }, game.Token);
            Assert.Equal(0, Score(partial));
            Assert.Equal(team.Id, Target(partial, "armor"));
        }
        var fallen = await game.Red.Apply(new { type = "figure.defeat", figureId = team.FigureIds[^1] }, game.Token);
        Assert.Equal(7, Score(fallen));
        Assert.Null(Target(fallen, "armor"));
        var end = await game.Red.Apply(new { type = "figure.defeat", figureId = leader.FigureIds[0] }, game.Token);
        Assert.Equal(12, Score(end));
        Assert.Equal(new DefeatedCosts(0, 12), end.SkirmishResult!.DefeatedCosts);
        Assert.Equal(end.SkirmishResult, (await game.Restart()).SkirmishResult);
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(7, Score(undo));
        Assert.Equal(leader.Id, Target(undo, "light"));
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task DeploymentZoneOwnershipSurvivesRestartAndChangingInitiative(string selectedZone)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        static EffectOp Score(string seat) => JsonSerializer.Deserialize<EffectOp>(
            $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":1}""", Database.Json)!;
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s with
            {
                Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
            }).ToArray(),
            Effects = [
                new("home", 1, new("unit", "p2-unit-3"), "triggered", [RuleTiming.RoundEnd], [Score("p2")])
                    { Conditions = new("deploymentZone") },
                new("away", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.RoundEnd], [Score("p1")])
                    { Conditions = new("deploymentZone") { ZoneOwner = "opponent" } }
            ]
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var initial = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var zone = await game.Pending(game.Blue, await game.Choose(game.Red, initial, "p2"));
        var first = await game.Choose(game.Blue, zone, selectedZone);
        Assert.Null(first.Action.Choice);
        await game.Restart();
        var swapped = await game.Blue.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal("p1", swapped.Initiative);
        Assert.Equal(1, swapped.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(0, swapped.Trackers.Single(t => t.Id == "vp-p1").Value);
        var again = await game.Red.Apply(new { type = "round.end" }, game.Token);
        Assert.Equal(2, again.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(0, again.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("valid", null)]
    [InlineData("over", "不能超过 18")]
    [InlineData("regular", "全部独特")]
    [InlineData("foreign", "同一阵营")]
    [InlineData("third", "同一阵营")]
    public async Task PublicUpgradesChangeArmyAndDeckLimits(string kind, string? error)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var card = new CardDef("allies", "联合编队", "upgrade", 1, null, null, "p1")
        {
            SkirmishUpgrade = new("field", "regular", true)
                { CommandCostBonus = 3, UniqueArmy = true, Allies = new("station", 1) }
        };
        var extra = new CardDef("shield", "盾牌", "upgrade", 1, null, null, "p1")
            { SkirmishUpgrade = new(kind == "third" ? "sea" : "station", "regular", true) };
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Unique = kind != "regular", Faction = u.Id == "p1-unit-3" ? "station" : "field"
            }).ToArray(),
            Cards = [.. demo.Cards.Select(c => c.Id == "p1-card-01" ? c with { Cost = kind == "over" ? 4 : 3 } : c),
                card, extra]
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "allies", zoneId = "p1-play" }, game.Token);
        if (kind is "third" or "foreign")
            await game.Red.Apply(new { type = "card.add", defId = "shield", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var result = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        if (error is null)
            Assert.True(result.Ok, result.Error);
        else
        {
            Assert.False(result.Ok);
            Assert.Contains(error, result.Error);
        }
    }

    [Theory]
    [InlineData(1, "helper", null)]
    [InlineData(2, "helper", "不能超过 1 组")]
    [InlineData(1, "guard", "允许的标签")]
    public async Task UnitRosterRulesAreCheckedBeforeDeployment(int groups, string tag, string? error)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var rule = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"validateRoster","faction":"field","tags":["helper"],"maxGroups":1}""", Database.Json)!;
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Faction = u.Id == "p1-unit-2" ? "station" : "field", Tags = u.Id == "p1-unit-2" ? [tag] : []
            }).ToArray(),
            Effects = [new("mixed", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.SkirmishSetupComplete], [rule])]
        });
        await game.Group("p1", 3);
        for (var i = 0; i < groups; i++)
            await game.Group("p1", 2);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var result = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        Assert.Equal(error is null, result.Ok);
        if (error is not null)
            Assert.Contains(error, result.Error);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("opponent")]
    [InlineData("duplicate")]
    public async Task DiscountRequiresOwnUniqueUnitAndAppliesOnceBeforeInitiative(string kind)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var card = new CardDef("kit", "轻装", "upgrade", -3, null, null, "p1")
        {
            SkirmishUpgrade = new(null, "regular", true)
            {
                RequiredUnitId = kind == "opponent" ? "p2-unit-3" : "p1-unit-3"
            }
        };
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Unique = true, Cost = u.Id == "p2-unit-3" ? 40 : 21
            }).ToArray(),
            Cards = [.. demo.Cards, card, card with { Id = "extra", Name = "减重" }]
        });
        await game.Group("p1", 3);
        await game.Group("p1", 2);
        await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        if (kind == "duplicate")
            await game.Red.Apply(new { type = "card.add", defId = "extra", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        if (kind == "valid")
        {
            var view = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
            Assert.Contains("部署费用较低", view.Action.Choice!.Prompt);
            Assert.NotNull(view.Action.Choice.Options);
            return;
        }
        var rejected = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        Assert.False(rejected.Ok);
        Assert.Contains(kind == "opponent" ? "指定的部署单位" : "一张专属升级牌", rejected.Error);
    }

    [Theory]
    [InlineData("subset")]
    [InlineData("missing")]
    [InlineData("intersection")]
    public async Task RosterListChecksEveryFriendlyDeploymentAgainstEachUpgrade(string mode)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        CardDef Kit(string id, string[] allowed) => new(id, id, "upgrade", 1, null, null, null)
            { SkirmishUpgrade = new(null, "regular") { AllowedArmyUnitIds = allowed } };
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with { Cost = 4 }).ToArray(),
            Cards = [.. demo.Cards, Kit("kit", ["p1-unit-1", "p1-unit-2", "p1-unit-3"]),
                Kit("limit", ["p1-unit-3"])]
        });
        await game.Group("p1", 3);
        await game.Group("p1", mode == "missing" ? 4 : 2);
        await game.Group("p2", 3);
        await game.Red.Apply(new { type = "card.add", defId = "kit", zoneId = "p1-play" }, game.Token);
        if (mode == "intersection")
            await game.Red.Apply(new { type = "card.add", defId = "limit", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        if (mode == "subset")
        {
            var view = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
            Assert.Null(view.Action.Choice!.Options);
            Assert.Contains("部署费用较低", (await game.Pending(game.Blue, view)).Action.Choice!.Prompt);
            return;
        }
        var rejected = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        Assert.False(rejected.Ok);
        Assert.Contains(mode == "missing" ? "「kit」的组军名单" : "「limit」的组军名单", rejected.Error);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("campaign")]
    [InlineData("exclusive")]
    public async Task RosterListRequiresDistinctUsableUnitsAndAllowsTheRequiredUnit(string mode)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var upgrade = new SkirmishUpgradeDef(null, "regular")
        {
            AllowedArmyUnitIds = mode switch
            {
                "empty" => [],
                "duplicate" => ["p1-unit-3", "p1-unit-3"],
                "unknown" => ["unknown"],
                _ => ["p1-unit-3"]
            },
            RequiredUnitId = mode == "exclusive" ? "p1-unit-1" : null
        };
        var package = demo with
        {
            Id = "roster",
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" && mode == "campaign"
                ? u with { Mode = "campaign" } : u with { Unique = true }).ToArray(),
            Cards = [.. demo.Cards, new("kit", "编队", "upgrade", 1, null, null, null) { SkirmishUpgrade = upgrade }]
        };
        using var result = await http.PutAsJsonAsync("/api/packages/roster", package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("组军名单", await result.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null, true, -1)]
    [InlineData("unknown", true, -1)]
    [InlineData("p1-unit-3", false, -1)]
    [InlineData("p1-unit-3", true, -6)]
    public async Task InvalidUpgradeDiscountDoesNotImport(string? unitId, bool unique, int cost)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = new CardDef("kit", "轻装", "upgrade", cost, null, null, "p1")
            { SkirmishUpgrade = new(null, "regular") { RequiredUnitId = unitId } };
        var package = demo with
        {
            Id = "invalid-discount", Cards = [.. demo.Cards, card],
            Units = demo.Units.Select(u => u with { Unique = unique, Cost = 5 }).ToArray()
        };
        using var result = await http.PutAsJsonAsync("/api/packages/invalid-discount", package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task LowerCostChoosesInitiativeAndFirstPlayerChoosesZoneBeforeDeploymentAndDraw()
    {
        await using var game = new Game();
        var deck = await game.Demo();
        var upgrade = new CardDef("light", "探照灯", "upgrade", 2, null, null, "p2")
            { SkirmishUpgrade = new(null, "regular") };
        await game.JoinStandard(deck with { Cards = [.. deck.Cards, upgrade] });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 4);
        await game.Blue.Apply(new { type = "card.add", defId = "light", zoneId = "p2-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var initial = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Contains("部署费用较低", initial.Action.Choice!.Prompt);
        var waiting = await game.Blue.View(v => v.Seq == initial.Seq, game.Token);
        Assert.Null(waiting.Action.Choice!.Options);
        Assert.False((await game.Blue.Do(new { type = "round.end" }, game.Token)).Ok);
        var initiative = await game.Choose(game.Red, initial, "p2");
        var zone = await game.Pending(game.Blue, initiative);
        Assert.Equal("p2", zone.Initiative);
        var orient = await game.Choose(game.Blue, zone, "p1");
        Assert.Equal(2, orient.Action.Choice!.OptionCount);
        var cell = await game.Choose(game.Blue, orient, blue.FigureIds[0] + "@rotate");
        Assert.Equal(blue.FigureIds[0], cell.Action.Choice!.Placement?.FigureId);
        Assert.All(cell.Action.Choice.Options!, option =>
        {
            Assert.InRange(option.Cell!.Value.X, 0, 1);
            Assert.InRange(option.Cell.Value.Y, 3, 5);
        });
        var placed = await game.Choose(game.Blue, cell, "0,3");
        Assert.Equal(0, placed.Zones.Single(z => z.Id == "p2-hand").Count);
        var next = await game.Pending(game.Red, placed);
        Assert.Equal(red.FigureIds[0], next.Action.Choice!.Placement?.FigureId);
        var done = await game.Choose(game.Red, next, "11,3");
        Assert.Null(done.Action.Choice);
        Assert.Equal("p2", done.ActivationTurn);
        Assert.Equal(2, done.Figures.Single(f => f.Id == blue.FigureIds[0]).H);
        Assert.All(done.Zones.Where(z => z.Kind == "hand"), hand => Assert.Equal(3, hand.Count));
        Assert.All(done.Zones.Single(z => z.Id == "p2-hand").Cards, c => Assert.Null(c.DefId));
        var undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(next.Action.Choice.Id, undone.Action.Choice?.Id);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == blue.FigureIds[0]).X);
        undone = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal("p1", undone.Initiative);
        Assert.All(undone.Figures, figure => Assert.Null(figure.X));
        Assert.Equal(15, undone.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(0, undone.Zones.Single(z => z.Id == "p2-deck").Count);
        Assert.Contains(undone.Action.Available, action => action.Type == "skirmish.prepare");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("strike")]
    public async Task EqualCostsRollForInitiativeAndOnlyWinnerPicksZone(string? die)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.JoinStandard(demo with { Settings = new(null) { SkirmishInitiativeDie = die } });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var start = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var rolls = start.Log.Where(entry => entry.Text.Contains("先手骰距离")).ToArray();
        Assert.NotEmpty(rolls);
        Assert.All(rolls.SkipLast(1), roll => Assert.Contains("平手重掷", roll.Text));
        var last = System.Text.RegularExpressions.Regex.Match(rolls[^1].Text, @"距离 (\d+) 比 (\d+)");
        var a = int.Parse(last.Groups[1].Value);
        var b = int.Parse(last.Groups[2].Value);
        Assert.NotEqual(a, b);
        var faces = demo.Dice.Single(d => d.Id == (die ?? "aim")).Faces;
        Assert.Contains(faces, face => face.Accuracy == a);
        Assert.Contains(faces, face => face.Accuracy == b);
        Assert.Equal(a > b ? "p1" : "p2", start.Initiative);
        var other = await game.Blue.View(v => v.Seq == start.Seq, game.Token);
        Assert.Null((a > b ? other : start).Action.Choice!.Options);
        Assert.Contains("部署区", (a > b ? start : other).Action.Choice!.Prompt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastDeploymentRestoresInitiativeForOpeningChoice(bool automatic)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        // 两种朝向都合法。缺一个角时，选定朝向便只剩一个落点。
        int[][] cells = automatic ? [[11, 9], [10, 9], [11, 8]] : [[11, 9], [10, 9], [11, 8], [10, 8]];
        var choose = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"choose","choiceId":"signal","source":["甲","乙"],"required":true,"prompt":"选择信号"}""",
            Database.Json)!;
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-4" ? u with { Cost = 9 } : u).ToArray(),
            Scenarios = demo.Scenarios.Select(s => s with
            {
                Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", cells)]
            }).ToArray(),
            Effects = [new("signal", 1, new("scenario", demo.Scenarios[0].Id), "triggered",
                [RuleTiming.SkirmishSetupComplete], [choose])]
        });
        await game.Group("p1", 3);
        var blue = await game.Group("p2", 4);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var start = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var zone = await game.Choose(game.Red, start, "p1");
        var first = await game.Choose(game.Red, zone, "p1");
        var orientation = await game.Pending(game.Blue, first);
        var view = await game.Choose(game.Blue, orientation, blue.FigureIds[0]);
        if (!automatic)
            view = await game.Choose(game.Blue, view, view.Action.Choice!.Options![0].Id);
        Assert.Equal("p1", view.Action.WaitingFor);
        var prompt = await game.Pending(game.Red, view);
        Assert.Equal("选择信号", prompt.Action.Choice!.Prompt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlacementPreservesSpaceForLargeBasesAndOnlyOffersNearestOverflow(bool large)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        int[][] cells = large ? [[0, 0], [1, 0], [2, 0]] : [[0, 0]];
        await game.JoinStandard(demo with
        {
            Scenarios = demo.Scenarios.Select(s => s with
            {
                Zones = [new("p1", "北区", cells), new("p2", "南区", [[11, 9]])]
            }).ToArray()
        });
        var first = await game.Group("p1", 3);
        await game.Group("p1", large ? 4 : 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var start = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var selected = await game.Choose(game.Blue, start, "p1");
        var zone = await game.Pending(game.Red, selected);
        var figures = await game.Choose(game.Red, zone, "p1");
        var options = await game.Choose(game.Red, figures, first.FigureIds[0]);
        Assert.Equal(large ? new[] { "0,0", "2,0" } : ["0,1", "1,0", "1,1"], Ids(options));
        var done = await game.Choose(game.Red, options, large ? "0,0" : "1,0");
        Assert.Equal(0, done.Figures.Single(f => f.GroupId == first.Id).X);
        Assert.Equal(1, done.Figures.Single(f => f.Owner == "p1" && f.GroupId != first.Id).X);
        Assert.Null(done.Action.Choice);
        Assert.All(done.Figures, f => Assert.NotNull(f.X));

        static string[] Ids(TableView view) => view.Action.Choice!.Options!.Select(o => o.Id).Order().ToArray();
    }

    [Fact]
    public async Task PreparePreviewChecksOnlyOwnRosterAndUsesSubmissionReason()
    {
        await using var game = new Game();
        await game.JoinStandard(await game.Demo());
        var red = await game.Red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, game.Token);
        var blue = await game.Blue.View(v => v.Seq == red.Seq, game.Token);
        Assert.True(Prepare(blue).Enabled);
        var rejected = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        Assert.False(rejected.Ok);
        Assert.False(Prepare(red).Enabled);
        Assert.Equal(rejected.Error, Prepare(red).Reason);

        for (var i = 1; i <= 15; i++)
            red = await game.Red.Apply(new { type = "card.add", defId = $"p1-card-{i:00}", zoneId = "p1-deck" }, game.Token);
        Assert.True(Prepare(red).Enabled);
        var other = await game.Blue.Apply(new { type = "group.create", owner = "p2", unitDefId = "p2-unit-3" }, game.Token);
        Assert.False(Prepare(other).Enabled);
        var unchanged = await game.Red.View(v => v.Seq == other.Seq, game.Token);
        Assert.True(Prepare(unchanged).Enabled);
        Assert.Null(Prepare(unchanged).Reason);
        var ready = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Equal("p1", Assert.Single(ready.SkirmishReadySeats!));

        static ActionOptionView Prepare(TableView view) => view.Action.Available.Single(a => a.Type == "skirmish.prepare");
    }

    [Theory]
    [InlineData("unique", "同名部署牌")]
    [InlineData("elite", "同名部署牌")]
    [InlineData("regular", "同名部署牌")]
    [InlineData("mixed", "同一阵营")]
    [InlineData("cost", "40")]
    [InlineData("count", "15 张")]
    [InlineData("price", "总费用不能超过 15")]
    [InlineData("copies", "超过牌面份数")]
    [InlineData("missing", "缺少牌面份数")]
    public async Task StandardSetupRejectsIllegalArmiesAndCommandDecksBeforeRevealingCards(string kind, string error)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.JoinStandard(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Faction = kind == "mixed" && u.Id == "p1-unit-2" ? "field" : "station",
                Rank = kind == "elite" ? "elite" : "regular",
                Unique = kind == "unique", Cost = kind == "cost" ? 21 : 5,
                Name = kind == "unique" ? $"守卫，{u.Name}" : u.Name
            }).ToArray(),
            Cards = demo.Cards.Select(c => c with { CommandLimit = kind == "missing" ? null : 2 }).ToArray()
        });
        var count = kind switch { "elite" => 3, "regular" => 5, _ => 2 };
        await game.Group("p1", 3);
        for (var i = 1; i < count; i++)
            await game.Group("p1", kind is "unique" or "mixed" ? 2 : 3);
        await game.Group("p2", 3);
        if (kind is "copies" or "price" or "missing")
            await game.Red.Apply(new { type = "card.add", defId = kind == "price" ? "p1-card-03" : "p1-card-01",
                zoneId = "p1-deck", count = 15 }, game.Token);
        var rejected = await game.Red.Do(new { type = "skirmish.prepare" }, game.Token);
        Assert.False(rejected.Ok);
        Assert.Contains(error, rejected.Error);
        Assert.DoesNotContain("快速推进", rejected.Error);
        if (kind is "copies" or "price" or "missing")
        {
            var other = await game.Blue.Do(new { type = "skirmish.prepare" }, game.Token);
            Assert.Contains("蓝方", other.Error);
            Assert.DoesNotContain(error, other.Error);
        }
    }

    [Theory]
    [InlineData(false, "p1")]
    [InlineData(false, "p2")]
    [InlineData(true, "p1")]
    public async Task ZoneUpgradeKeepsDrawnMissionButOpponentDeploysFirstUnlessBothHaveIt(bool both, string zone)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var upgrade = new CardDef("scout", "侦察", "upgrade", 1, null, null, null)
            { SkirmishUpgrade = new(null, "regular") { ChooseZoneDeployLast = true } };
        var start = demo.Scenarios.Single(s => s.Id == "supplies") with
        {
            SkirmishMissionDecks = new() { ["p1"] = ["supplies"], ["p2"] = ["signals"] }
        };
        var mission = demo.Scenarios.Single(s => s.Id == "signals") with
        {
            Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
        };
        await game.JoinStandard(demo with
        {
            Cards = [.. demo.Cards, upgrade], Scenarios = [start, mission],
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray()
        });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Blue.Apply(new { type = "card.add", defId = "scout", zoneId = "p2-play" }, game.Token);
        if (both)
            await game.Red.Apply(new { type = "card.add", defId = "scout", zoneId = "p1-play" }, game.Token);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var startView = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var drawn = await game.Choose(game.Red, startView, "p2");
        Assert.Equal("signals", drawn.ScenarioId);
        Assert.Equal(both ? "p2" : "p1", drawn.Initiative);
        Assert.Null(drawn.Action.Choice!.Options);
        var restored = await game.Restart();
        var done = await game.Choose(game.Blue, restored, zone);
        Assert.Null(done.Action.Choice);
        Assert.Equal(zone == "p1" ? 0 : 11, done.Figures.Single(f => f.GroupId == blue.Id).X);
        Assert.Equal(zone == "p1" ? 11 : 0, done.Figures.Single(f => f.GroupId == red.Id).X);
        var deployments = done.Log.Where(entry => entry.Text.Contains("部署到")).ToArray();
        Assert.Equal(2, deployments.Length);
        var first = both ? blue : red;
        Assert.Equal($"{first.Label}部署到本方部署区", deployments[0].Text);
        Assert.All(deployments, entry => Assert.EndsWith("部署到本方部署区", entry.Text));
        Assert.Equal(both ? "p2" : "p1", done.ActivationTurn);
        Assert.Single(done.Log, entry => entry.Text.Contains("抽到任务"));
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal("supplies", undo.ScenarioId);
        Assert.All(undo.Figures, f => Assert.Null(f.X));
    }

    [Fact]
    public async Task WinnerDrawsFromOwnMissionDeckBeforeZoneChoiceAndRestartAndUndoKeepTheRightMap()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var map = demo.Maps[0] with { Id = "second-map" };
        var start = demo.Scenarios.Single(s => s.Id == "supplies") with
        {
            SkirmishMissionDecks = new() { ["p1"] = ["supplies"], ["p2"] = ["signals"] }
        };
        var mission = demo.Scenarios.Single(s => s.Id == "signals") with
        {
            MapId = map.Id, Zones = [new("p1", "北区", [[0, 0]]), new("p2", "南区", [[11, 9]])]
        };
        await game.JoinStandard(demo with
        {
            Maps = [.. demo.Maps, map], Scenarios = [start, mission],
            Units = demo.Units.Select(u => u.Id == "p2-unit-3" ? u with { Cost = 9 } : u).ToArray()
        });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Decks();
        await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        var prepare = new { type = "skirmish.prepare" };
        var before = await game.Red.Apply(prepare, game.Token);
        Assert.Equal("supplies", before.ScenarioId);
        var result = await game.Choose(game.Red, before, "p2");
        var drawn = await game.Pending(game.Blue, result);
        Assert.Equal("signals", drawn.ScenarioId);
        Assert.Equal(map.Id, drawn.Map.Id);
        Assert.All(drawn.Tokens, t => Assert.Equal("beacon", t.DefId));
        Assert.Equal(new[] { "北区", "南区" }, drawn.Action.Choice!.Options!.Select(option => option.Label));
        var restored = await game.Restart();
        Assert.Equal(drawn.ScenarioId, restored.ScenarioId);
        Assert.Equal(drawn.Action.Choice.Id, restored.Action.Choice!.Id);
        Assert.Equal(drawn.Tokens.Select(t => t.Id), restored.Tokens.Select(t => t.Id));
        var done = await game.Choose(game.Blue, restored, "p1");
        Assert.Null(done.Action.Choice);
        Assert.Single(done.Log, entry => entry.Text.Contains("抽到任务"));
        var undo = await game.Red.Apply(new { type = "undo" }, game.Token);
        Assert.Equal("supplies", undo.ScenarioId);
        Assert.Equal(before.Map.Id, undo.Map.Id);
        Assert.Equal(before.Tokens.Select(t => t.Id), undo.Tokens.Select(t => t.Id));
        var replay = await game.Red.Apply(prepare, game.Token);
        var other = await game.Choose(game.Red, replay, "p1");
        Assert.Equal("supplies", other.ScenarioId);
        Assert.DoesNotContain(other.Action.Choice!.Options!, option => option.Label == "北区");
    }

    [Theory]
    [InlineData("die")]
    [InlineData("copies")]
    [InlineData("upgrade")]
    [InlineData("unknown")]
    [InlineData("duplicate")]
    [InlineData("missingSeat")]
    public async Task InvalidOpeningMetadataIsRejectedOnImport(string kind)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with
        {
            Id = "invalid-opening",
            Scenarios = demo.Scenarios.Select(scenario => scenario with
            {
                SkirmishMissionDecks = kind switch
                {
                    "unknown" => new() { ["p1"] = ["unknown"], ["p2"] = ["signals"] },
                    "duplicate" => new() { ["p1"] = ["signals", "signals"], ["p2"] = ["supplies"] },
                    "missingSeat" => new() { ["p1"] = ["supplies"] },
                    _ => null
                }
            }).ToArray(),
            Settings = kind == "die" ? new(null) { SkirmishInitiativeDie = "guard" } : null,
            Cards = demo.Cards.Select(card => kind switch
            {
                "copies" => card with { CommandLimit = 0 },
                "upgrade" => card with { SkirmishUpgrade = new(null, "regular") },
                _ => card
            }).ToArray()
        };
        using var result = await http.PutAsJsonAsync("/api/packages/invalid-opening", package);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothArmiesStayPrivateUntilEachSeatConfirms(bool random)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var kit = new CardDef("lamp", "照明装备", "upgrade", 1, null, null, null)
            { SkirmishUpgrade = new(null, "regular") };
        await game.JoinStandard(demo with
        {
            Cards = [.. demo.Cards, kit],
            Scenarios = demo.Scenarios.Select(s => random && s.Id == "supplies"
                ? s with { SkirmishMissionDecks = new() { ["p1"] = ["supplies"], ["p2"] = ["supplies"] } } : s).ToArray()
        });
        using var http = game.App.CreateClient();
        http.DefaultRequestHeaders.Add("X-Player-Id", game.Red.PlayerId);
        var planId = Guid.NewGuid();
        using var saved = await http.PutAsJsonAsync($"/api/plans/{planId}", new
        {
            name = "开场", packageId = "opening",
            groups = new[] { new { unitDefId = "p1-unit-3", count = 1, label = "保密小队" } },
            cards = Array.Empty<object>()
        }, game.Token);
        saved.EnsureSuccessStatusCode();
        var first = random
            ? await game.Red.Apply(new { type = "plan.apply", planId }, game.Token)
            : await game.Red.Apply(new { type = "group.create", owner = "p1",
                unitDefId = "p1-unit-3", label = "保密小队" }, game.Token);
        Assert.DoesNotContain("保密小队", await http.GetStringAsync("/api/rooms", game.Token));
        Assert.DoesNotContain("保密小队", await http.GetStringAsync($"/api/rooms/{first.RoomId}/package", game.Token));
        var added = await game.Red.Apply(new { type = "card.add", zoneId = "p1-play", defId = kit.Id }, game.Token);
        var pushed = await game.Blue.View(v => v.Seq == added.Seq, game.Token);
        Assert.Empty(pushed.Groups);
        Assert.Empty(pushed.Figures);
        Assert.Null(pushed.UndoTarget);
        Assert.Empty(pushed.Log);
        Assert.Equal(0, pushed.Zones.Single(z => z.Id == "p1-play").Count);
        Assert.False((await game.Blue.Do(new { type = "undo" }, game.Token)).Ok);
        Assert.False((await game.Blue.Do(new { type = "group.remove", groupId = first.Groups[0].Id }, game.Token)).Ok);
        await using (var observer = new TableSession(game.App))
        {
            var snapshot = await observer.Connect(first.RoomId, "旁观", game.Token);
            Assert.Empty(snapshot.Groups);
            Assert.Empty(snapshot.Log);
            Assert.Empty(snapshot.Zones.SelectMany(z => z.Cards));
        }
        await game.Group("p2", 3);
        await game.Decks();
        var ready = await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Single(ready.Groups);
        var cancelled = await game.Red.Apply(new { type = "skirmish.unready" }, game.Token);
        Assert.Empty(cancelled.SkirmishReadySeats!);
        await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.False((await game.Red.Do(new { type = "skirmish.prepare" }, game.Token)).Ok);
        Assert.False((await game.Red.Do(new { type = "round.end" }, game.Token)).Ok);
        var restored = await game.Restart();
        Assert.Equal("p1", Assert.Single(restored.SkirmishReadySeats!));
        Assert.Equal("p2", Assert.Single(restored.Groups).Owner);
        Assert.All(restored.Zones.Where(z => z.Owner == "p1"), z => Assert.Equal(0, z.Count));
        Assert.DoesNotContain(restored.Log, line => line.Text.Contains("保密小队") || line.Text.Contains("照明装备"));
        var opened = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Null(opened.SkirmishReadySeats);
        Assert.Equal(2, opened.Groups.Count);
        Assert.Contains(opened.Groups, g => g.Label == "保密小队");
        Assert.Equal(kit.Id, Assert.Single(opened.Zones.Single(z => z.Id == "p1-play").Cards).DefId);
        Assert.Equal(2, (await game.Red.View(v => v.Seq == opened.Seq, game.Token)).Groups.Count);
        var undone = await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal("p2", Assert.Single(undone.Groups).Owner);
        Assert.DoesNotContain(undone.Log, line => line.Text.Contains("部署费用"));
        Assert.Equal(2, undone.SkirmishReadySeats!.Length);
        Assert.Null(undone.UndoTarget);
        Assert.False((await game.Blue.Do(new { type = "skirmish.unready" }, game.Token)).Ok);
        Assert.False((await game.Red.Do(new { type = "undo" }, game.Token)).Ok);
        Assert.False((await game.Blue.Do(new { type = "group.remove", groupId = undone.Groups[0].Id }, game.Token)).Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacingAnArmyIsAtomicAndOnlyHappensDuringPrivateSetup(bool free)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        await game.Join(demo, freeSetup: free);
        using var http = game.App.CreateClient();
        http.DefaultRequestHeaders.Add("X-Player-Id", game.Red.PlayerId);
        async Task<Guid> SavePlan(HttpClient client, string label, string card)
        {
            var id = Guid.NewGuid();
            using var result = await client.PutAsJsonAsync($"/api/plans/{id}", new
            {
                name = label, packageId = "opening",
                groups = new[] { new { unitDefId = "p1-unit-3", count = 1, label } },
                cards = Enumerable.Range(1, 15).Select(i => new { cardDefId = i == 1 ? card : $"p1-card-{i:00}", count = 1 })
            }, game.Token);
            result.EnsureSuccessStatusCode();
            return id;
        }
        var other = await game.Group("p2", 3);
        await game.Blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = "p2-card-01" }, game.Token);
        var first = await game.Red.Apply(new { type = "plan.apply", planId = await SavePlan(http, "甲组", "p1-card-01") }, game.Token);
        Assert.Equal(free, first.FreeSetup);
        var original = first.Groups.Single(g => g.Owner == "p1");
        if (!free)
        {
            await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
            await game.Red.Apply(new { type = "skirmish.unready" }, game.Token);
        }
        var hand = await game.Red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, game.Token);
        var second = await game.Red.Apply(new { type = "plan.apply", planId = await SavePlan(http, "乙组", "p1-card-01") }, game.Token);
        Assert.Equal(free ? 2 : 1, second.Groups.Count(g => g.Owner == "p1"));
        Assert.Equal(free ? 30 : 15, second.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(free ? 1 : 0, second.Zones.Single(z => z.Id == "p1-hand").Count);
        Assert.Contains(second.Groups, g => g.Label == "乙组");
        var blue = await game.Restart();
        Assert.Equal(free, blue.FreeSetup);
        Assert.Equal(other.Id, blue.Groups.Single(g => g.Owner == "p2").Id);
        Assert.Equal(1, blue.Zones.Single(z => z.Id == "p2-deck").Count);
        using var current = game.App.CreateClient();
        current.DefaultRequestHeaders.Add("X-Player-Id", game.Red.PlayerId);
        using var edit = await current.PutAsJsonAsync("/api/packages/opening", demo with
            { Id = "opening", Cards = [.. demo.Cards, demo.Cards[0] with { Id = "later" }] }, game.Token);
        edit.EnsureSuccessStatusCode();
        var invalid = await SavePlan(current, "丙组", "later");
        var rejected = await game.Red.Do(new { type = "plan.apply", planId = invalid }, game.Token);
        Assert.Equal("找不到卡牌定义", rejected.Error);
        var undo = await game.Red.Apply(new { type = "undo", undoTargetId = second.UndoTarget!.Id }, game.Token);
        Assert.Equal(original.Id, undo.Groups.Single(g => g.Owner == "p1").Id);
        Assert.Equal(15, undo.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id,
            undo.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id);
    }

    [Theory]
    [InlineData("p1", false)]
    [InlineData("p2", false)]
    [InlineData("p1", true)]
    [InlineData("p2", true)]
    public async Task LeavingAfterUndoingDeploymentKeepsBothArmiesLocked(string departing, bool swap)
    {
        await using var game = new Game();
        await game.JoinStandard(await game.Demo());
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Decks();
        await game.Red.Apply(new { type = "skirmish.prepare" }, game.Token);
        var opened = await game.Blue.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Equal(2, opened.Groups.Count);
        await game.Blue.Apply(new { type = "undo" }, game.Token);
        Assert.Equal(2, (await game.Restart()).SkirmishReadySeats!.Length);

        var leaving = departing == "p1" ? game.Red : game.Blue;
        var other = departing == "p1" ? game.Blue : game.Red;
        Assert.True((await leaving.Invoke<TableResult>("LeaveSeat", [], game.Token)).Ok);
        await leaving.View(v => v.You != departing, game.Token);
        var next = swap ? other : leaving;
        Assert.True((await next.Invoke<TableResult>("TakeSeat", [departing], game.Token)).Ok);
        var returned = await next.View(v => v.You == departing, game.Token);
        Assert.Equal(2, returned.SkirmishReadySeats!.Length);
        Assert.Equal(departing == "p1" ? red.Id : blue.Id, Assert.Single(returned.Groups).Id);
        Assert.Equal(15, returned.Zones.Single(z => z.Id == $"{departing}-deck").Count);
        if (swap)
        {
            var vacant = departing == "p1" ? "p2" : "p1";
            Assert.True((await leaving.Invoke<TableResult>("TakeSeat", [vacant], game.Token)).Ok);
        }
        Assert.False((await game.Red.Do(new { type = "skirmish.unready" }, game.Token)).Ok);
        Assert.False((await game.Blue.Do(new { type = "skirmish.unready" }, game.Token)).Ok);
        var deployed = await next.Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.Null(deployed.SkirmishReadySeats);
        Assert.Equal(red.Id, deployed.Groups.Single(g => g.Owner == "p1").Id);
        Assert.Equal(blue.Id, deployed.Groups.Single(g => g.Owner == "p2").Id);
    }

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task LeavingDuringSetupClearsOnlyDepartingArmyEvenAfterOtherSeatUndoes(string readySeat)
    {
        await using var game = new Game();
        await game.JoinStandard(await game.Demo());
        await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Decks();
        var ready = await (readySeat == "p1" ? game.Red : game.Blue).Apply(new { type = "skirmish.prepare" }, game.Token);
        Assert.False((await game.Red.Invoke<TableResult>("TakeSeat", ["p2"], game.Token)).Ok);
        Assert.True((await game.Red.Invoke<TableResult>("LeaveSeat", [], game.Token)).Ok);
        var kept = await game.Blue.View(v => v.Seq > ready.Seq, game.Token);
        Assert.Equal(blue.Id, Assert.Single(kept.Groups).Id);
        Assert.Equal(15, kept.Zones.Single(z => z.Id == "p2-deck").Count);
        Assert.Equal(readySeat == "p2", kept.SkirmishReadySeats!.Contains("p2"));
        Assert.DoesNotContain("p1", kept.SkirmishReadySeats!);
        await game.Blue.Apply(new { type = "undo" }, game.Token);
        await game.Restart();
        Assert.True((await game.Red.Invoke<TableResult>("TakeSeat", ["p1"], game.Token)).Ok);
        var cleared = await game.Red.View(v => v.You == "p1", game.Token);
        Assert.Empty(cleared.Groups);
        Assert.Empty(cleared.Figures);
        Assert.Empty(cleared.Zones.SelectMany(z => z.Cards));
        Assert.Empty(cleared.Log);
        Assert.Null(cleared.UndoTarget);
        Assert.False((await game.Red.Do(new { type = "undo" }, game.Token)).Ok);
        Assert.True((await game.Red.Invoke<TableResult>("LeaveSeat", [], game.Token)).Ok);
        Assert.True((await game.Blue.Invoke<TableResult>("TakeSeat", ["p1"], game.Token)).Ok);
        var moved = await game.Blue.View(v => v.You == "p1", game.Token);
        Assert.Empty(moved.Groups);
        Assert.True((await game.Red.Invoke<TableResult>("TakeSeat", ["p2"], game.Token)).Ok);
        var other = await game.Red.View(v => v.You == "p2", game.Token);
        Assert.Empty(other.Groups);
        Assert.Empty(other.Zones.SelectMany(z => z.Cards));
    }

    internal sealed class Game : IAsyncDisposable
    {
        private readonly TactableApp storage = new();
        private TactableApp app;
        internal TactableApp App => app;
        private string room = null!;

        public Game() => app = new(storage.DataPath);

        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        internal CancellationToken Token => timeout.Token;
        internal TableSession Red { get; private set; } = null!;
        internal TableSession Blue { get; private set; } = null!;

        internal async Task<PackageDef> Demo()
        {
            using var http = app.CreateClient();
            return (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", Token))!;
        }

        internal Task JoinStandard(PackageDef demo) => Join(demo, freeSetup: false);

        internal async Task Join(PackageDef demo, bool freeSetup = true)
        {
            using var http = app.CreateClient();
            var package = demo with { Id = "opening" };
            using var result = await http.PutAsJsonAsync("/api/packages/opening", package, Token);
            Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(Token));
            room = await TableSession.Create(http, Token, packageId: package.Id, freeSetup: freeSetup);
            Red = new TableSession(app);
            Blue = new TableSession(app);
            await Red.Join(room, "红队", "p1", Token);
            await Blue.Join(room, "蓝队", "p2", Token);
        }

        internal async Task<TableView> Restart()
        {
            var red = Red.PlayerId;
            var blue = Blue.PlayerId;
            await Red.DisposeAsync();
            await Blue.DisposeAsync();
            await app.DisposeAsync();
            app = new(storage.DataPath);
            Red = new TableSession(app, red);
            Blue = new TableSession(app, blue);
            await Red.Connect(room, "红队", Token);
            return await Blue.Connect(room, "蓝队", Token);
        }

        internal async Task<GroupView> Group(string owner, int number) =>
            (await (owner == "p1" ? Red : Blue).Apply(new { type = "group.create", owner, unitDefId = $"{owner}-unit-{number}" }, Token)).Groups[^1];

        internal async Task Decks()
        {
            foreach (var seat in new[] { "p1", "p2" })
                for (var i = 1; i <= 15; i++)
                    await (seat == "p1" ? Red : Blue).Apply(new { type = "card.add", defId = $"{seat}-card-{i:00}", zoneId = $"{seat}-deck" }, Token);
        }

        internal Task<TableView> Pending(TableSession player, TableView current) =>
            player.View(v => v.Seq == current.Seq && v.Action.Choice?.Options is not null, Token);

        internal async Task<TableView> Choose(TableSession player, TableView view, string optionId)
        {
            var choice = view.Action.Choice!;
            Assert.Contains(choice.Options!, option => option.Id == optionId);
            return await player.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId,
                seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, Token);
        }

        public async ValueTask DisposeAsync()
        {
            if (Red is not null) await Red.DisposeAsync();
            if (Blue is not null) await Blue.DisposeAsync();
            await app.DisposeAsync();
            await storage.DisposeAsync();
            timeout.Dispose();
        }
    }
}

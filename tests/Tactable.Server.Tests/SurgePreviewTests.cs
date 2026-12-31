using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed partial class AttackPipelineTests
{
    private static Task<SurgePreview> QuerySurges(TableSession session, TableView view, CancellationToken token,
        params string[] surgeIds) =>
        session.Invoke<SurgePreview>("QuerySurgePreview", [new { choiceId = view.Action.Choice!.Id, surgeIds }], token);

    [Theory]
    [InlineData(false, "无人会被波及")]
    [InlineData(true, "只会波及友军")]
    public async Task SurgeWarningsKeepIneffectiveChoicesPurchasable(bool nearby, string reason)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """
            [{"cost":1,"blast":1},{"cost":1,"damage":1,"blast":1},{"cost":1,"recoverDamage":1}]
            """, nearbyAlly: nearby, effects: """
            [{"id":"clean","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "operations":[{"type":"removeCondition","conditionId":"stun","target":{"kind":"self"}}]}]
            """);
        var buttons = view.Action.Choice!.Options!;
        Assert.Equal(["1", "finish", "0", "2", "3"], buttons.Select(o => o.Id));
        Assert.False(buttons[0].NoEffect);
        Assert.True(buttons[2].NoEffect);
        Assert.Equal(reason, buttons[2].NoEffectReason);
        Assert.Equal("没有可恢复的伤害", buttons[3].NoEffectReason);
        Assert.Equal("没有可移除的状态", buttons[4].NoEffectReason);
        var done = await player.Apply(Spend(view, "0", "2"), token);
        Assert.Equal(2, Assert.Single(done.Rolls).Steps!.SurgesSpent.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SurgeWarningsDoNotDistinguishUnrevealedObjects(bool damageable)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """[{"cost":1,"blast":1}]""",
            hiddenObject: damageable);
        var buttons = view.Action.Choice!.Options!;
        Assert.Equal(["0", "finish"], buttons.Select(option => option.Id));
        Assert.False(buttons[0].NoEffect);
        Assert.Null(buttons[0].NoEffectReason);
        var paid = await player.Apply(Spend(view, "0"), token);
        var seen = await other.View(v => v.Seq == paid.Seq && v.Rolls.Any(r => r.Applied), token);
        var adjacent = seen.Tokens.Single(item => item.X == 4 && item.Y == 2);
        Assert.Equal(damageable ? 1 : 0, adjacent.Damage ?? 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SurgeWarningsCheckBlastConversionAndLegalTargets(bool distantEnemy)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """[{"cost":1,"blast":1}]""",
            distantEnemy: distantEnemy, effects: """
            [{"id":"base","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["attack.declare"],"operations":[{"type":"addBlast","amount":1}]},
             {"id":"transfer","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["attack.damage"],
              "conditions":{"type":"all","all":[{"type":"compare","ref":"attack.blast","operator":"gt","value":0},
                {"type":"hasTargets","target":{"kind":"range","anchor":"attack.targetCell","relation":"enemy",
                 "range":2,"objectKind":"figure","excludeRef":"attack.target"}}]},
              "operations":[{"type":"reduceBlast","storeAs":"diverted"},
                {"type":"choose","choiceId":"other","required":true,"prompt":"转给谁？",
                 "source":{"kind":"range","anchor":"attack.targetCell","relation":"enemy",
                  "range":2,"objectKind":"figure","excludeRef":"attack.target"}},
                {"type":"damage","amount":{"ref":"diverted"},"target":{"kind":"context","selector":"choice.other"}}]}]
            """);
        var blast = Assert.Single(view.Action.Choice!.Options!, option => option.Id == "0");
        Assert.Equal(!distantEnemy, blast.NoEffect);
        if (!distantEnemy)
            return;
        var victim = view.Figures.Single(f => f.X == 4 && f.Y == 3);
        var paid = await player.Apply(Spend(view, "0"), token);
        if (paid.Action.Choice is { Kind: "effect" })
            paid = await player.Apply(Choose(paid, victim.Id), token);
        Assert.Equal(2, paid.Figures.Single(f => f.Id == victim.Id).Damage);
    }

    [Fact]
    public async Task SurgeWarningsAllowBlastRewardsAfterAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """[{"cost":1,"blast":1}]""",
            effects: """
            [{"id":"echo","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["attack.after"],
              "conditions":{"type":"compare","ref":"attack.blast","operator":"gt","value":0},
              "operations":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}]
            """);
        Assert.False(view.Action.Choice!.Options!.Single(option => option.Id == "0").NoEffect);
        var paid = await player.Apply(Spend(view, "0"), token);
        Assert.Equal(1, paid.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task SurgeWarningsAllowFriendlyDamageResponses()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """[{"cost":1,"blast":1}]""",
            nearbyAlly: true, effects: """
            [{"id":"signal","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-2"},
              "mode":"triggered","timing":["figure.damageSuffered"],
              "conditions":{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"damage.figure"}},
              "operations":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}]
            """);
        Assert.False(view.Action.Choice!.Options!.Single(option => option.Id == "0").NoEffect);
        var paid = await player.Apply(Spend(view, "0"), token);
        Assert.Equal(1, paid.Trackers.Single(r => r.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("exhaust")]
    [InlineData("readyCard")]
    public async Task SurgePreviewIncludesRequiredZoneCardChoice(string operation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var exhaust = operation == "exhaust";
        var (_, _, view) = await OfferSurges(app, player, other, token, cardPair: exhaust, readyCard: !exhaust, effects: $$"""
            [{"id":"rotate","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "operations":[{"type":"{{operation}}","zone":"p1-play","chooser":"p1"}]}]
            """);
        var button = (await QuerySurges(player, view, token)).Options!.Single(o => o.Id == "3");
        Assert.True(button.Possible);
        Assert.Equal("pendingChoice", button.PossibleReason);
        var group = await QuerySurges(player, view, token, "3");
        Assert.True(group.Possible);
        Assert.Equal("pendingChoice", group.PossibleReason);
        var next = await player.Apply(Spend(view, "3"), token);
        Assert.Equal(exhaust ? 2 : 1, next.Action.Choice!.OptionCount);
        var id = next.Action.Choice.Options![0].Id;
        var selected = await player.Apply(Choose(next, id), token);
        Assert.Equal(exhaust, selected.Zones.Single(z => z.Id == "p1-play").Cards.Single(c => c.Id == id).Exhausted);
    }

    [Fact]
    public async Task SurgePreviewOnlyFlagsPublicPierceResponseForPurchasesWithPierce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, effects: """
            [{"id":"shield","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"activated","timing":["defense.resolve"],"operations":[{"type":"reducePierce","amount":1}]}]
            """);
        var first = await QuerySurges(player, view, token, "0");
        Assert.False(first.Possible);
        Assert.Null(first.PossibleReason);
        Assert.Equal("response", first.Options!.Single(o => o.Id == "1").PossibleReason);
        var combined = await QuerySurges(player, view, token, "0", "1");
        Assert.True(combined.Possible);
        Assert.Equal("response", combined.PossibleReason);
    }

    [Fact]
    public async Task SurgePreviewMatchesEachButtonAndOnlyTheChooserCanQueryBeforeSubmitting()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token);
        var empty = await QuerySurges(player, view, token);
        Assert.True(empty.Ok);
        Assert.Equal(view.ViewOrder, empty.ViewOrder);
        Assert.Equal(Assert.Single(view.Rolls).Estimate, empty.Estimate);
        Assert.False(empty.Possible);
        var options = view.Action.Choice!.Options!.Where(o => o.Id != "finish").ToArray();
        Assert.Equal(options.Select(o => o.Id), empty.Options!.Select(o => o.Id));
        foreach (var button in options)
        {
            var add = Assert.Single(empty.Options!, o => o.Id == button.Id);
            Assert.True(add.CanSelect);
            Assert.Equal(button.Preview, add.Preview);
            var single = await QuerySurges(player, view, token, button.Id);
            Assert.Equal(add.Preview, single.Preview);
            Assert.Equal(add.Estimate, single.Estimate);
        }
        var denied = await QuerySurges(other, view, token, "1");
        Assert.False(denied.Ok);
        Assert.Null(denied.Estimate);
        Assert.Null(denied.Options);
        foreach (var invalid in new string[][] { ["1", "1"], ["0", "2"], ["finish"], ["9"] })
            Assert.False((await QuerySurges(player, view, token, invalid)).Ok);

        var first = await QuerySurges(player, view, token, "1");
        Assert.Equal(view.ViewOrder, first.ViewOrder);
        Assert.Equal(1, first.Estimate!.NetSurge);
        var more = Assert.Single(first.Options!, o => o.CanSelect);
        Assert.Equal("0", more.Id);
        Assert.Equal("本次攻击已使用这项能力", first.Options!.Single(o => o.Id == "1").Reason);
        Assert.Equal("还差1电", first.Options!.Single(o => o.Id == "2").Reason);
        var group = await QuerySurges(player, view, token, "1", "0");
        Assert.Equal(more.Estimate, group.Estimate);
        Assert.Equal(3, group.Estimate!.NetDamage);
        Assert.Equal(0, group.Estimate.NetSurge);
        var done = await player.Apply(Spend(view, "1", "0"), token);
        Assert.Equal(group.Estimate, Assert.Single(done.Rolls).Tally);
        Assert.Contains(done.Log, line => line.Text.Contains("完成规则选择") && line.Summary?.Contains("花 2 电") == true);
        Assert.Equal(2, Assert.Single(done.Rolls).Steps!.SurgesSpent.Length);
        Assert.False((await QuerySurges(player, view, token, "1")).Ok);
    }

    [Fact]
    public async Task SurgePreviewCapsPierceAtBlockAndChecksDistanceAfterAllThreePurchases()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, """
            [{"cost":1,"damage":1,"condition":"stun"},{"cost":1,"pierce":4},{"cost":1,"accuracy":1}]
            """, accuracy: 2, surges: 3);
        var shortRange = await QuerySurges(player, view, token, "0", "1");
        Assert.False(shortRange.Estimate!.Hit);
        Assert.Equal(0, shortRange.Estimate.NetDamage);
        var add = Assert.Single(shortRange.Options!, o => o.CanSelect);
        Assert.Equal("2", add.Id);
        var total = await QuerySurges(player, view, token, "0", "1", "2");
        Assert.False(total.Possible);
        Assert.Equal(add.Estimate, total.Estimate);
        Assert.True(total.Estimate!.Hit);
        Assert.Equal(4, total.Estimate.NetDamage);
        Assert.Contains("附加 1 种状态", total.Preview);
        var done = await player.Apply(Spend(view, "0", "1", "2"), token);
        Assert.Equal(total.Estimate, Assert.Single(done.Rolls).Tally);
        Assert.Contains(done.Figures, f => f.Conditions.Contains("stun"));
    }

    [Fact]
    public async Task SurgePreviewUsesNumericScriptAndDefenderPierceReduction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, effects: """
            [{"id":"boost","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "operations":[{"type":"modifyRoll","roll":"attack","field":"damage","delta":2}]},
             {"id":"armor","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"triggered","timing":["defense.resolve"],"operations":[{"type":"reducePierce","amount":1}]}]
            """);
        var first = await QuerySurges(player, view, token, "3");
        Assert.Equal(3, first.Estimate!.NetDamage);
        var total = await QuerySurges(player, view, token, "3", "1");
        Assert.Equal(total.Estimate, first.Options!.Single(o => o.Id == "1").Estimate);
        Assert.Equal(3, total.Estimate!.NetDamage);
        var done = await player.Apply(Spend(view, "3", "1"), token);
        Assert.Equal(total.Estimate, Assert.Single(done.Rolls).Tally);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SurgePreviewDistinguishesImmediateAndDamageDependentConditions(bool miss)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var change = miss ? """{"type":"forceAttackMiss"}"""
            : """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""";
        var (_, _, view) = await OfferSurges(app, player, other, token, effects: $$"""
            [{"id":"shock","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "operations":[{{change}},{"type":"applyCondition","conditionId":"stun","target":{"kind":"target"},
                "requiresAttackDamage":{{(miss ? "false" : "true")}}}]}]
            """);
        var total = await QuerySurges(player, view, token, "3");
        Assert.False(total.Possible);
        Assert.Equal(!miss, total.Estimate!.Hit);
        Assert.Equal(miss ? 0 : 2, total.Estimate.NetDamage);
        Assert.Contains("附加 1 种状态", total.Preview);
        var done = await player.Apply(Spend(view, "3"), token);
        Assert.Equal(total.Estimate, Assert.Single(done.Rolls).Tally);
        Assert.Contains(done.Figures, f => f.Conditions.Contains("stun"));
    }

    [Fact]
    public async Task SurgePreviewDoesNotRollOrApplyPartOfAnUncertainPurchase()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, effects: """
            [{"id":"variable","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "operations":[{"type":"modifyRoll","roll":"attack","field":"damage","delta":2},
                {"type":"roll","dice":["green"],"storeAs":"additional"}]}]
            """);
        var store = app.Services.GetRequiredService<RoomStore>();
        var before = Assert.Single(store.LoadActive());
        var first = await QuerySurges(player, view, token, "0");
        Assert.False(first.Possible);
        var add = first.Options!.Single(o => o.Id == "3");
        Assert.True(add.Possible);
        Assert.Equal("pendingChoice", add.PossibleReason);
        var planned = await QuerySurges(player, view, token, "0", "3");
        Assert.True(planned.Possible);
        Assert.Equal(add.Estimate, planned.Estimate);
        Assert.Equal(first.Estimate!.NetDamage, planned.Estimate!.NetDamage);
        Assert.Equal(0, planned.Estimate.NetSurge);
        Assert.Equal(view.ViewOrder, planned.ViewOrder);
        var after = Assert.Single(store.LoadActive());
        Assert.Equal(before.Seq, after.Seq);
        Assert.Equal(before.Log.Count, after.Log.Count);
        Assert.Equal(before.UndoSnapshots.Count, after.UndoSnapshots.Count);
        Assert.Equal(before.Board.RandomPositions, after.Board.RandomPositions);
        Assert.Empty(after.Board.Attack!.Purchases);
        var done = await player.Apply(Spend(view, "0"), token);
        Assert.Equal(first.Estimate, Assert.Single(done.Rolls).Tally);
    }
}

using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed partial class AttackPipelineTests
{
    private const string NumericSurges = """
        [{"cost":1,"damage":1,"maxUses":2},{"cost":1,"pierce":1},{"cost":2,"damage":3}]
        """;

    private static object Spend(TableView view, string optionId, params string[] nextSurgeIds) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, nextSurgeIds,
        seq = view.Seq, requestId = Guid.NewGuid().ToString()
    };

    private static async Task<(string Room, object Attack, TableView Offer)> OfferSurges(
        TactableApp app, TableSession player, TableSession other, CancellationToken token,
        string abilities = NumericSurges, int accuracy = 3, int dodge = 0, string effects = "[]",
        bool readyCard = false, bool? response = null, int surges = 2, bool nearbyAlly = false,
        bool? hiddenObject = null, bool distantEnemy = false, bool cardPair = false)
    {
        var room = await CreateRoom(app, token, accuracy, dodge, rerolls: 0, customize: package =>
        {
            SetFaces(package["dice"]!.AsArray().Single(d => (string?)d!["id"] == "strike")!,
                damage: 3, surge: surges, accuracy);
            var units = package["units"]!.AsArray();
            units.Single(u => (string?)u!["id"] == "p1-unit-1")!["surges"] = JsonNode.Parse(abilities);
            var defender = units.Single(u => (string?)u!["id"] == "p2-unit-1")!;
            defender["size"] = JsonNode.Parse("""{"w":1,"h":1}""");
            defender["health"] = 10;
            if (response is not null)
                package["cards"]!.AsArray().Single(c => (string?)c!["id"] == "p1-card-01")!["commandUser"]
                    = JsonNode.Parse("""{"anyFigure":true}""");
            if (hiddenObject is not null)
                package["tokens"]!.AsArray().Single(t => (string?)t!["id"] == "beacon")!["attackable"] =
                    hiddenObject.Value ? JsonNode.Parse("""{"health":8}""") : null;
            package["effects"] = JsonNode.Parse(effects);
        });
        await player.Join(room, "红方", "p1", token);
        await other.Join(room, "蓝方", "p2", token);
        var attacker = await Deploy(player, "p1-unit-1", "p1", 1, 1, token);
        var target = await Deploy(other, "p2-unit-1", "p2", 4, 1, token);
        if (hiddenObject is not null)
            await other.Apply(new { type = "token.place", defId = "beacon", x = 4, y = 2, faceUp = false }, token);
        if (distantEnemy)
            await Deploy(other, "p2-unit-1", "p2", 4, 3, token);
        if (cardPair)
            foreach (var defId in new[] { "p1-card-01", "p1-card-02" })
                await player.Apply(new { type = "card.add", zoneId = "p1-play", defId }, token);
        if (nearbyAlly)
            await Deploy(player, "p1-unit-2", "p1", 4, 2, token);
        if (readyCard)
        {
            var added = await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
            var cardId = Assert.Single(added.Zones.Single(z => z.Id == "p1-play").Cards).Id;
            await player.Apply(new { type = "card.exhaust", cardId }, token);
        }
        if (response == true)
            await player.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        await player.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
        var attack = Attack(attacker.Id, target.Id);
        return (room, attack, await player.Apply(attack, token));
    }

    [Fact]
    public async Task SurgeOrderRejectsWholeListBeforePaymentAndReplaysOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (room, attack, view) = await OfferSurges(app, player, other, token);
        Assert.Equal(2, view.Action.Choice!.Options!.Single(o => o.Id == "0").SurgeUsesLeft);
        foreach (var invalid in new[] { Spend(view, "1", "1"), Spend(view, "0", "2"), Spend(view, "0", "9"),
                     Spend(view, "finish", "0"), Spend(view, "1", "finish") })
            Assert.False((await player.Do(invalid, token)).Ok);
        await using var reconnected = new TableSession(app, player.PlayerId);
        var pending = await reconnected.Connect(room, "红方", token);
        Assert.Equal(view.Action.Choice.Id, pending.Action.Choice!.Id);
        Assert.Empty(Assert.Single(pending.Rolls).Steps!.SurgesSpent);
        var order = Spend(pending, "1", "0");
        var done = await reconnected.Apply(order, token);
        Assert.True((await reconnected.Do(order, token)).Ok);
        var roll = Assert.Single(done.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(new[] { 1, 0 }, roll.Steps!.SurgesSpent.Select(s => s.Pierce));
        Assert.Equal(3, roll.Tally!.NetDamage);
        var seen = await other.View(v => v.Rolls.Any(r => r.Applied), token);
        Assert.Equal(roll.Steps.SurgesSpent, Assert.Single(seen.Rolls).Steps!.SurgesSpent);

        Assert.Empty((await reconnected.Apply(new { type = "undo" }, token)).Rolls);
        var again = await reconnected.Apply(attack, token);
        Assert.Equal(roll.Dice, Assert.Single(again.Rolls).Dice);
        var repeated = await reconnected.Apply(Spend(again, "0", "0"), token);
        Assert.Equal(2, Assert.Single(repeated.Rolls).Steps!.SurgesSpent.Length);
    }

    [Fact]
    public async Task LegacySurgeQuestionRestartsAndEmptySuffixStopsAfterOne()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var id = Guid.NewGuid().ToString();
        TableView pending;
        string room;
        object attack;
        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var player = new TableSession(app, id);
            await using var other = new TableSession(app);
            (room, attack, var offered) = await OfferSurges(app, player, other, token);
            pending = await player.Apply(Choose(offered, "0"), token);
            Assert.Equal("surge", pending.Action.Choice!.Kind);
            Assert.Null(pending.Action.Choice.NextSurgeIds);
        }
        // 旧版逐项答的本地测试存档没有每项剩余次数。恢复时从攻击记录计算，不能靠按钮上的字段。
        await using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage.DataPath, "tactable.db")
        }.ToString()))
        {
            await db.OpenAsync(token);
            await using var command = db.CreateCommand();
            command.CommandText = """
                UPDATE rooms SET snapshot = json_remove(snapshot,
                    '$.pendingBatch.choice.options[0].surgeUsesLeft',
                    '$.pendingBatch.choice.options[1].surgeUsesLeft')
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", room);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(token));
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, id);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(pending.Action.Choice.Id, resumed.Action.Choice!.Id);
        Assert.All(resumed.Action.Choice.Options!, o => Assert.Null(o.SurgeUsesLeft));
        var planned = await QuerySurges(restored, resumed, token, "1");
        Assert.Equal(3, planned.Estimate!.NetDamage);
        Assert.Equal(0, planned.Estimate.NetSurge);
        var done = await restored.Apply(Choose(resumed, "finish"), token);
        Assert.Single(Assert.Single(done.Rolls).Steps!.SurgesSpent);
        await restored.Apply(new { type = "undo" }, token);
        var again = await restored.Apply(attack, token);
        var stopped = await restored.Apply(Spend(again, "0"), token);
        Assert.True(Assert.Single(stopped.Rolls).Applied);
        Assert.Single(Assert.Single(stopped.Rolls).Steps!.SurgesSpent);
        Assert.Equal(1, Assert.Single(stopped.Rolls).Tally!.NetSurge);
    }

    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(0, 0, false)]
    [InlineData(3, 1, false)]
    public async Task SurgeSkipComparesCombinationsAndExplainsUnusedSurges(int accuracy, int dodge, bool ask)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token,
            """[{"cost":1,"accuracy":1},{"cost":1,"accuracy":1},{"cost":1,"damage":1}]""", accuracy, dodge);
        if (ask)
        {
            var done = await player.Apply(Spend(view, "0", "1"), token);
            Assert.True(Assert.Single(done.Rolls).Tally!.Hit);
            return;
        }
        var seen = await other.View(v => v.Rolls.Any(r => r.Applied), token);
        foreach (var result in new[] { view, seen })
        {
            var roll = Assert.Single(result.Rolls);
            Assert.True(roll.Applied);
            Assert.Empty(roll.Steps!.SurgesSpent);
            Assert.Contains("剩 2 电，花了也不改变结果", roll.AttackDetails!);
        }
    }

    [Theory]
    [InlineData("recoverDamage", "1")]
    [InlineData("blast", "1")]
    [InlineData("condition", "\"stun\"")]
    public async Task SurgeSkipNeverDiscardsNonNumericBenefits(string field, string value)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token,
            $$"""[{"cost":1,"{{field}}":{{value}}}]""", dodge: 1);
        Assert.Equal("surge", view.Action.Choice!.Kind);
    }

    [Fact]
    public async Task SurgeOrderResumesAfterChoiceAndRestartWithoutExposingOrRebuyingTheTail()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var id = Guid.NewGuid().ToString();
        TableView pending;
        string room;
        await using (var app = new TactableApp(storage.DataPath))
        {
            await using var player = new TableSession(app, id);
            await using var other = new TableSession(app);
            (room, _, var offered) = await OfferSurges(app, player, other, token, effects: """
                [{"id":"surge-direction","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
                  "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
                  "operations":[{"type":"choose","choiceId":"route","source":["left","right"],"required":true,"prompt":"选择方向"},
                    {"type":"modifyRoll","roll":"attack","field":"damage","delta":1}]}]
                """);
            pending = await player.Apply(Spend(offered, "3", "0"), token);
            Assert.Contains("选择方向", pending.Action.Choice!.Prompt);
            var seen = await other.View(v => v.Rolls.Any(r => r.Steps?.SurgesSpent.Length == 1), token);
            Assert.Null(seen.Action.Choice!.NextSurgeIds);
            Assert.Null(seen.Action.Choice.Options);
            Assert.Single(Assert.Single(pending.Rolls).Steps!.SurgesSpent);
        }
        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, id);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(pending.Action.Choice.Id, resumed.Action.Choice!.Id);
        var done = await restored.Apply(Choose(resumed, resumed.Action.Choice.Options![0].Id), token);
        var roll = Assert.Single(done.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(2, roll.Steps!.SurgesSpent.Length);
        Assert.Equal(3, roll.Tally!.NetDamage);
    }

    [Fact]
    public async Task InvalidatedSurgeOrderOffersOnlyUnspentBudgetToOwner()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (room, _, offered) = await OfferSurges(app, player, other, token, readyCard: true, effects: """
            [{"id":"ready-one","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01","allowExhausted":true},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "conditions":{"type":"cardState","state":"exhausted"},
              "operations":[{"type":"readyCard","card":"source.card"}]},
             {"id":"ready-two","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01","allowExhausted":true},
              "mode":"activated","timing":["attack.surgeResolve"],"cost":{"type":"surge","amount":1},
              "conditions":{"type":"cardState","state":"exhausted"},
              "operations":[{"type":"readyCard","card":"source.card"}]}]
            """);
        var pending = await player.Apply(Spend(offered, "3", "4"), token);
        Assert.Equal(new[] { "4" }, pending.Action.Choice!.NextSurgeIds);
        Assert.DoesNotContain(pending.Action.Choice.Options!, o => o.Id == "4");
        var seen = await other.View(v => v.Rolls.Any(r => r.Steps?.SurgesSpent.Length == 1), token);
        Assert.Null(seen.Action.Choice!.NextSurgeIds);
        Assert.Null(seen.Action.Choice.Options);
        await using var restored = new TableSession(app, player.PlayerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(new[] { "4" }, resumed.Action.Choice!.NextSurgeIds);
        Assert.False((await restored.Do(Spend(resumed, "0", "1"), token)).Ok);
        var roll = Assert.Single((await restored.Apply(Spend(resumed, "0"), token)).Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(2, roll.Steps!.SurgesSpent.Length);
        Assert.Equal(2, roll.Tally!.NetDamage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SurgeSkipDoesNotProbeAHiddenResponse(bool held)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var (_, _, view) = await OfferSurges(app, player, other, token, dodge: 1, response: held, effects: """
            [{"id":"adjust-result","schemaVersion":1,
              "source":{"kind":"card","ref":"p1-card-01","commandResponse":"attacker"},
              "mode":"triggered","timing":["attack.resolve"],
              "operations":[{"type":"modifyRoll","roll":"current","field":"dodge","delta":-1}]}]
            """);
        Assert.Equal("surge", view.Action.Choice!.Kind);
        var planned = await QuerySurges(player, view, token, "0");
        Assert.True(planned.Possible);
        Assert.Equal("hidden", planned.PossibleReason);
        Assert.False(planned.Estimate!.Hit);
        Assert.Equal(0, planned.Estimate.NetDamage);
        Assert.Equal(new[] { "0", "1", "2", "finish" }, view.Action.Choice.Options!.Select(o => o.Id));
    }

    [Theory]
    [InlineData("attack.surgeResolve")]
    [InlineData("attack.after")]
    public async Task SurgeSkipKeepsPaymentTriggersAndEffectsReadingTheBalance(string timing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        await using var player = new TableSession(app);
        await using var other = new TableSession(app);
        var check = timing == "attack.after"
            ? """ "conditions":{"type":"compare","ref":"attack.netSurge","operator":"eq","value":1},"""
            : "";
        var (_, _, view) = await OfferSurges(app, player, other, token, dodge: 1, effects: $$"""
            [{"id":"observe-spend","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["{{timing}}"],{{check}}
              "operations":[{"type":"damage","target":{"kind":"self"},"amount":1}]}]
            """);
        Assert.Equal("surge", view.Action.Choice!.Kind);
        var done = await player.Apply(Spend(view, "0"), token);
        Assert.Equal(1, done.Figures.Single(f => f.Id == Assert.Single(done.Rolls).AttackerFigureId).Damage);
    }
}

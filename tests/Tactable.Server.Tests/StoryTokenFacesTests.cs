using System.Text.Json.Nodes;
using Tactable.Server.Table;

namespace Tactable.Server.Tests;

public sealed class StoryTokenFacesTests
{
    [Fact]
    public async Task TargetSelectionAndConfirmationKeepBothFacesHiddenUntilDeclaration()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = await StoryDataTests.StoryPackage(http);
        var scenario = package["scenarios"]![0]!;
        scenario["tokens"] = JsonNode.Parse("""
            [{"defId":"crate","ref":"crate","x":5,"y":0,"faceUp":false,"attackable":{"health":8}},
             {"defId":"crate","ref":"near","x":5,"y":1,"faceUp":false,"attackable":{"health":8}}]
            """);
        scenario["script"]!["setup"]!["actions"] = JsonNode.Parse("""
            [{"type":"token.assign","refs":["crate","near"],"defIds":["beacon","crate"],
              "shuffle":true,"revealOnAttackOrDamage":true}]
            """);
        package["effects"] = JsonNode.Parse("""
            [{"id":"opening-shot","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "operations":[{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}]}]
            """);
        var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
        unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"]}""");
        using var imported = await StoryDataTests.Import(http, package);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        await using var hero = new TableSession(app) { ConfirmAttacks = false };
        var room = await StoryEngineTests.Start(http, hero.PlayerId, token);
        await hero.Connect(room, "运输队", token);
        var setup = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var group = setup.Groups[^1];
        await hero.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 5, y = 0 }, token);
        var start = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Task<TableView> Choose(TableView view, string optionId) => hero.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, view.Seq, requestId = Guid.NewGuid()
        }, token);
        var choosing = await Choose(start, "attack");
        Assert.Equal("attack.target", choosing.Action.Choice!.Kind);
        var options = choosing.Action.Choice.Options!;
        Assert.Equal(2, options.Length);
        Assert.All(options, o => Assert.StartsWith("暗面标记（第 ", o.Label));
        var confirm = await Choose(choosing, options.Single(o => o.Cell is { Y: 0 }).Id);
        Assert.Equal("attack.confirm", confirm.Action.Choice!.Kind);
        Assert.Equal("确认攻击", confirm.Action.Choice.Prompt);
        Assert.Equal(new[] { "攻击", "重新选择" }, confirm.Action.Choice.Options!.Select(o => o.Label));
        Assert.All(confirm.Tokens, t => { Assert.Null(t.DefId); Assert.Null(t.Color); });
        var declared = await Choose(confirm, "attack");
        Assert.True(declared.Tokens.Single(t => t.Y == 0).FaceUp);
        Assert.False(declared.Tokens.Single(t => t.Y == 1).FaceUp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssignedFacesStayHiddenAndTargetedRevealCanBeUndone(bool shuffle)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        var heroId = Guid.NewGuid().ToString();
        string room;
        string[] faces;
        string firstId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var definitions = package["tokens"]!.AsArray();
            definitions.Single(item => (string?)item!["id"] == "crate")!["backColor"] = "#345678";
            definitions.Single(item => (string?)item!["id"] == "beacon")!["backColor"] = "#789abc";
            var scenario = package["scenarios"]![0]!;
            scenario["tokens"]!.AsArray().Add(JsonNode.Parse("""{"defId":"crate","x":2,"y":2,"ref":"second","faceUp":false}"""));
            var script = scenario["script"]!;
            script["events"] = JsonNode.Parse("""
                [{"id":"show","name":"揭示标记","mode":"manual","when":{"type":"manual"},"hint":{"text":"公布第一枚"},
                  "actions":[{"type":"token.reveal","ref":"crate"}]}]
                """);
            var assign = JsonNode.Parse("""
                {"type":"token.assign","refs":["crate","second"],"defIds":["beacon","crate"]}
                """)!;
            if (shuffle)
            {
                assign["shuffle"] = true;
                script["setup"]!["actions"] = new JsonArray(assign);
            }
            else
            {
                var events = script["events"]!.AsArray();
                events.Add(JsonNode.Parse("""
                    {"id":"assign","name":"分配标记","when":{"type":"round","timing":"start","rounds":[1]},
                     "choice":{"seat":"p1","options":["signal-first","crate-first"]}}
                    """));
                events.Add(JsonNode.Parse("""
                    {"id":"signal-first","name":"信号灯在前","audience":"p1","mode":"manual","hint":{"text":"确定位置"},"when":{"type":"manual"}}
                    """));
                events[^1]!["actions"] = new JsonArray(assign);
                events.Add(JsonNode.Parse("""
                    {"id":"crate-first","name":"补给箱在前","audience":"p1","mode":"manual","hint":{"text":"确定位置"},"when":{"type":"manual"},
                     "actions":[{"type":"token.assign","refs":["crate","second"],"defIds":["crate","beacon"]}]}
                    """));
            }

            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            var initialHero = await hero.Connect(room, "运输队", token);
            Assert.All(initialHero.Tokens.Where(item => !item.FaceUp), item =>
            {
                Assert.Null(item.DefId);
                Assert.Null(item.Color);
                Assert.Equal("#345678", item.BackColor);
            });
            var assigned = await officer.Join(room, "守卫", "p1", token);
            if (!shuffle)
            {
                Assert.Null(initialHero.Action.Choice!.Options);
                var pending = assigned.Action.Choice!;
                Assert.Equal(2, pending.Options!.Length);
                assigned = await officer.Apply(new
                {
                    type = "choice.resolve", choiceId = pending.Id, optionId = "signal-first", seq = assigned.Seq, requestId = "assign-faces"
                }, token);
                var hidden = await hero.View(view => view.Seq == assigned.Seq, token);
                Assert.DoesNotContain(hidden.Story!.Events, item => item.Id == "signal-first");
            }

            var pair = assigned.Tokens.Where(item => !item.FaceUp).ToArray();
            Assert.Equal(2, pair.Length);
            Assert.All(pair, item => Assert.Equal("#345678", item.BackColor));
            faces = pair.Select(item => item.DefId!).ToArray();
            Assert.Equal(new[] { "beacon", "crate" }, faces.Order().ToArray());
            if (!shuffle)
                Assert.Equal("beacon", faces[0]);
            firstId = pair[0].Id;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var rejoinedOfficer = new TableSession(restarted, officerId);
        await using var rejoinedHero = new TableSession(restarted, heroId);
        var restored = await rejoinedOfficer.Connect(room, "守卫", token);
        Assert.Equal(faces, restored.Tokens.Where(item => !item.FaceUp).Select(item => item.DefId!).ToArray());
        await rejoinedHero.Connect(room, "运输队", token);
        var revealed = await rejoinedOfficer.Apply(new { type = "story.trigger", eventId = "show" }, token);
        var seen = await rejoinedHero.View(view => view.Seq == revealed.Seq, token);
        Assert.Equal(faces[0], Assert.Single(seen.Tokens, item => item.Id == firstId).DefId);
        var hiddenToken = Assert.Single(seen.Tokens, item => !item.FaceUp);
        Assert.Null(hiddenToken.DefId);
        Assert.Equal("#345678", hiddenToken.BackColor);

        var undone = await rejoinedOfficer.Apply(new { type = "undo" }, token);
        Assert.Equal(faces, undone.Tokens.Where(item => !item.FaceUp).Select(item => item.DefId!).ToArray());
        var hiddenAgain = await rejoinedHero.View(view => view.Seq == undone.Seq, token);
        Assert.All(hiddenAgain.Tokens.Where(item => !item.FaceUp), item => Assert.Null(item.DefId));
    }

    [Theory]
    [InlineData(false, null, 2)]
    [InlineData(true, null, 2)]
    [InlineData(true, true, 4)]
    [InlineData(true, true, 3)]
    [InlineData(true, false, 4)]
    [InlineData(true, null, 2, true)]
    public async Task RandomTargetsHideFromBothSeatsUntilAttackedOrHurt(bool automatic, bool? guardPasses, int rolled, bool buyBlast = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var officerId = Guid.NewGuid().ToString();
        var heroId = Guid.NewGuid().ToString();
        string room;
        string attackerId;
        string targetId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var package = await StoryDataTests.StoryPackage(http);
            var scenario = package["scenarios"]![0]!;
            scenario["tokens"] = JsonNode.Parse("""
                [{"defId":"crate","ref":"crate","x":5,"y":0,"faceUp":false,"attackable":{"health":8}},
                 {"defId":"crate","ref":"near","x":5,"y":1,"faceUp":false,"attackable":{"health":8}}]
                """);
            if (guardPasses is not null)
            {
                var heroUnit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-3")!;
                heroUnit["attributes"] = JsonNode.Parse("""{"insight":["aim"]}""");
                var checkDie = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "aim")!;
                foreach (var face in checkDie["faces"]!.AsArray())
                    face!["surge"] = guardPasses == true ? 1 : 0;
                foreach (var item in scenario["tokens"]!.AsArray())
                    item!["attackable"]!["defense"] = JsonNode.Parse("""{"adjacentHeroTest":"insight"}""");
            }
            scenario["script"]!["setup"]!["actions"] = JsonNode.Parse("""
                [{"type":"token.assign","refs":["crate","near"],"defIds":["beacon","crate"],
                  "shuffle":true,"revealOnAttackOrDamage":true}]
                """);
            package["effects"] = JsonNode.Parse("""
                [{"id":"wave","schemaVersion":1,"source":{"kind":"unit","ref":"p2-unit-1"},
                  "mode":"triggered","timing":["attack.declare"],"operations":[{"type":"addBlast","amount":1}]}]
                """);
            var unit = package["units"]!.AsArray().Single(item => (string?)item!["id"] == "p2-unit-1")!;
            unit["attack"] = JsonNode.Parse("""{"type":"ranged","dice":["strike"],"rerolls":0}""");
            if (buyBlast)
            {
                package["effects"] = new JsonArray();
                unit["surges"] = JsonNode.Parse("""[{"cost":1,"blast":1}]""");
            }
            var die = package["dice"]!.AsArray().Single(item => (string?)item!["id"] == "strike")!;
            foreach (var face in die["faces"]!.AsArray())
            {
                face!["damage"] = rolled;
                face["accuracy"] = 8;
                face["surge"] = buyBlast ? 1 : 0;
            }
            using var imported = await StoryDataTests.Import(http, package);
            Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            room = await StoryEngineTests.Start(http, hero.PlayerId, token);
            var initial = await hero.Connect(room, "运输队", token);
            targetId = Assert.Single(initial.Tokens, t => t.Y == 0).Id;
            var assigned = await officer.Join(room, "守卫", "p1", token);
            foreach (var seat in new[] { initial, assigned })
                Assert.All(seat.Tokens, item =>
                {
                    Assert.False(item.FaceUp);
                    Assert.Null(item.DefId);
                    Assert.Null(item.Color);
                    Assert.Equal("暗面标记", item.Label);
                });
            var created = await hero.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
            var attacker = created.Figures.First(f => f.UnitDefId == "p2-unit-1");
            attackerId = attacker.Id;
            await hero.Apply(new { type = "figure.move", figureId = attackerId, x = 2, y = 0 }, token);
            if (guardPasses is not null)
            {
                var helpers = created.Figures.Where(f => f.UnitDefId == "p2-unit-3").ToArray();
                await hero.Apply(new { type = "figure.move", figureId = helpers[0].Id, x = 6, y = 0, reason = "就位" }, token);
                await hero.Apply(new { type = "figure.move", figureId = helpers[1].Id, x = 6, y = 1, reason = "就位" }, token);
                await hero.Apply(new { type = "group.setActivationTokens", groupId = helpers[0].GroupId, tokens = 2 }, token);
            }
            if (automatic)
            {
                var active = await hero.Apply(new { type = "activation.start", groupId = attacker.GroupId }, token);
                var landing = await hero.Invoke<LandingView>("QueryLanding", [new { figureId = attackerId, x = 2, y = 0 }], token);
                Assert.Contains(targetId, landing.AttackTargetIds);
                Assert.Equal(Assert.Single(active.Action.Available, a => a.Type == "attack").TargetIds, landing.AttackTargetIds);
                Assert.All(active.Tokens, t => Assert.Null(t.DefId));
            }
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var defender = new TableSession(restarted, officerId);
        await using var player = new TableSession(restarted, heroId);
        var restored = await defender.Connect(room, "守卫", token);
        Assert.All(restored.Tokens, item => Assert.Null(item.DefId));
        await player.Connect(room, "运输队", token);
        var target = new { kind = "token", id = targetId };
        var view = automatic
            ? await player.Apply(new { type = "attack.declare", attackerFigureId = attackerId, target }, token)
            : await player.Apply(new { type = "attack.roll", attackerFigureId = attackerId, target,
                attackDice = new[] { "strike" }, defenseDice = Array.Empty<string>() }, token);
        if (buyBlast)
        {
            var choice = view.Action.Choice!;
            Assert.False(choice.Options!.Single(option => option.Id == "0").NoEffect);
            Assert.False(view.Tokens.Single(t => t.Id != targetId).FaceUp);
            view = await player.Apply(new
            {
                type = "choice.resolve", choiceId = choice.Id, optionId = "0", view.Seq, requestId = Guid.NewGuid()
            }, token);
        }
        var seen = await defender.View(v => v.Seq == view.Seq && (!buyBlast || v.Rolls.Any(r => r.Applied)), token);
        foreach (var seat in new[] { view, seen })
        {
            var direct = Assert.Single(seat.Tokens, item => item.Id == targetId);
            Assert.True(direct.FaceUp);
            Assert.NotNull(direct.DefId);
            var attack = Assert.Single(seat.Rolls, r => r.Test is null);
            Assert.Equal(direct.Label, attack.TargetLabel);
            if (guardPasses is { } passed)
            {
                Assert.Equal(rolled, attack.Tally!.NetDamage);
                Assert.Equal(passed ? rolled - 3 : rolled, attack.DamageSuffered);
                Assert.Equal(attack.DamageSuffered, direct.Damage);
                var checks = seat.Rolls.Where(r => r.Test is not null).ToArray();
                // 主目标实伤为零时，不应让相邻物件再做一轮爆破减伤检定。
                Assert.Equal(attack.DamageSuffered == 0 ? 2 : 4, checks.Length);
                if (attack.DamageSuffered == 0)
                    Assert.All(seat.Figures.Where(f => f.UnitDefId == "p2-unit-3"), f => Assert.Equal(0, f.Damage));
                Assert.All(checks, r => Assert.Equal(passed, r.Test!.Passed));
            }
            else
                Assert.Single(seat.Rolls);
            Assert.Equal(automatic && guardPasses != true ? 2 : 1, seat.Log.Count(entry => entry.Text.Contains("揭示标记物")));
            var near = Assert.Single(seat.Tokens, item => item.Id != targetId);
            Assert.Equal(automatic && guardPasses != true, near.FaceUp);
            if (automatic && guardPasses != true)
            {
                Assert.Equal(1, near.Damage);
                var splash = Assert.Single(attack.Steps!.Others, item => item.FigureId is null);
                Assert.Equal((near.Label, 1, "blast"), (splash.Label, splash.Damage, splash.Reason));
                Assert.Equal(new[] { "beacon", "crate" }, seat.Tokens.Select(item => item.DefId).Order().ToArray());
            }
            else
            {
                Assert.Null(near.DefId);
                if (automatic)
                    Assert.DoesNotContain(attack.Steps!.Others, item => item.FigureId is null);
            }
        }

        var undone = await player.Apply(new { type = "undo" }, token);
        var hidden = await defender.View(v => v.Seq == undone.Seq, token);
        Assert.All(hidden.Tokens, item => Assert.Null(item.DefId));
    }
}

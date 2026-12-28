using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class SpatialEffectTests
{
    private const string AttackFollowUpEffect = """
        {
          "id":"follow-up","schemaVersion":1,
          "source":{"kind":"unit","ref":"p1-unit-1"},
          "mode":"triggered","timing":["attack.after"],
          "conditions":{"type":"compare","ref":"attack.damageSuffered","operator":"gt","value":0},
          "operations":[
            {"type":"choose","choiceId":"follow-up-target","required":false,"prompt":"选择后续目标",
             "source":{"kind":"range","relation":"enemy","objectKind":"figure","anchor":"source.figure",
                       "range":3,"lineOfSight":true,"excludeRef":"attack.target","limit":1}},
            {"type":"damage","target":{"kind":"context","selector":"choice.follow-up-target"},"amount":1}
          ]
        }
        """;

    [Fact]
    public async Task AttackFollowUpCanExcludeOriginalTargetAndKeepRangeAndSightFilters()
    {
        var room = await Create(AttackFollowUpEffect);
        room.Board.Figures.AddRange([
            Figure("attacker", 1, 1),
            Figure("original", 1, 0, "p2", "p2-unit-1"),
            Figure("visible", 1, 2, "p2", "p2-unit-1"),
            Figure("blocker", 3, 1, "p1", "p1-unit-2"),
            Figure("hidden", 4, 1, "p2", "p2-unit-1"),
            Figure("far", 6, 1, "p2", "p2-unit-1")
        ]);
        var batch = new RuleBatch("follow-up");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(
            Seat: "p1", FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(
                ("attack.target", "original"),
                ("attack.targetKind", "figure"),
                ("attack.damageSuffered", 1))));
        rules.Drain();

        Assert.True(rules.IsPaused);
        Assert.Equal(["visible", "@skip"], batch.Choice!.Options!.Select(option => option.Id));

        rules.Resolve("visible");
        rules.Drain();

        Assert.Equal(1, room.Board.Figures.Single(figure => figure.Id == "visible").Damage);
        Assert.All(room.Board.Figures.Where(figure => figure.Id != "visible"), figure => Assert.Equal(0, figure.Damage));
    }

    [Fact]
    public async Task OptionalAttackFollowUpDoesNotPauseWhenNoOtherTargetQualifies()
    {
        var room = await Create(AttackFollowUpEffect);
        room.Board.Figures.AddRange([
            Figure("attacker", 1, 1),
            Figure("original", 1, 0, "p2", "p2-unit-1"),
            Figure("far", 6, 1, "p2", "p2-unit-1")
        ]);
        var batch = new RuleBatch("follow-up");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(
            Seat: "p1", FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(
                ("attack.target", "original"),
                ("attack.targetKind", "figure"),
                ("attack.damageSuffered", 1))));

        rules.Drain();

        Assert.False(rules.IsPaused);
        Assert.Null(batch.Choice);
        Assert.All(room.Board.Figures, figure => Assert.Equal(0, figure.Damage));
    }

    [Theory]
    [InlineData("ally", false)]
    [InlineData("ally", true)]
    [InlineData("playerChoice", false)]
    [InlineData("playerChoice", true)]
    public async Task SightMayIncludeTheObserverOnlyByRequest(string kind, bool includeSelf)
    {
        var target = $$"""{"kind":"{{kind}}","objectKind":"figure","lineOfSight":true,"includeSelf":{{JsonSerializer.Serialize(includeSelf)}}}""";
        var room = await Create($$"""
            {
              "id":"signal","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["attack.after"],
              "conditions":{"type":"hasTargets","target":{{target}}},
              "operations":[{"type":"choose","choiceId":"receiver","required":true,"prompt":"选择接收者","source":{{target}}},
                            {"type":"damage","target":{"kind":"context","selector":"choice.receiver"},"amount":1}]
            }
            """);
        room.Board.Figures.AddRange([
            Figure("sender", 1, 1),
            Figure("friend", 1, 2, "p1", "p1-unit-2"),
            Figure("other", 1, 0, "p2", "p2-unit-1"),
            Figure("blocker", 3, 1, "p1", "p1-unit-2"),
            Figure("hidden", 4, 1, "p1", "p1-unit-2")
        ]);
        var batch = new RuleBatch("signal");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(Seat: "p1", FigureId: "sender", AttackId: "attack"));
        rules.Drain();

        var options = batch.Choice!.Options!.Select(option => option.Id).ToArray();
        Assert.Equal(includeSelf, options.Contains("sender"));
        Assert.Contains("friend", options);
        Assert.Equal(kind == "playerChoice", options.Contains("other"));
        Assert.DoesNotContain("hidden", options);
    }

    [Fact]
    public async Task TargetChoiceCanIgnoreFigureObstaclesWhileCheckingSight()
    {
        var effect = AttackFollowUpEffect.Replace("\"lineOfSight\":true,",
            "\"lineOfSight\":true,\"ignoreFigures\":true,");
        var room = await Create(effect);
        room.Board.Figures.AddRange([
            Figure("attacker", 1, 1),
            Figure("original", 1, 0, "p2", "p2-unit-1"),
            Figure("blocker", 3, 1, "p1", "p1-unit-2"),
            Figure("hidden", 4, 1, "p2", "p2-unit-1")
        ]);
        var batch = new RuleBatch("ignore-figure-obstacles");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(
            Seat: "p1", FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(
                ("attack.target", "original"),
                ("attack.targetKind", "figure"),
                ("attack.damageSuffered", 1))));

        rules.Drain();

        Assert.True(rules.IsPaused);
        Assert.Contains("hidden", batch.Choice!.Options!.Select(option => option.Id));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task DefeatObserversUseSightBeforeOtherFiguresLeave(bool blocked, int expected)
    {
        var room = await Create("""
            {"id":"signal","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
             "mode":"triggered","timing":["figure.defeated"],
             "conditions":{"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":"p1"},
             "operations":[{"type":"forEachTarget","limit":8,
               "target":{"kind":"context","selector":"defeat.observers","objectKind":"figure","seat":"p1"},
               "operations":[{"type":"damage","amount":1}]}]}
            """);
        var board = room.Board;
        board.Figures.AddRange([Figure("signal", 0, 1) with { Health = 1 }, Figure("far", 3, 1),
            Figure("near", 0, 0), Figure("other", 0, 2, "p2")]);
        if (blocked)
            board.Figures.Add(Figure("screen", 1, 1, "p2") with { Health = 1 });
        var rules = Batch(room, new("defeat"));
        FigureDamage.ApplyDamage(rules, "signal", 1);
        if (blocked)
            FigureDamage.ApplyDamage(rules, "screen", 1);
        rules.Drain();

        Assert.Null(board.Figures[0].X);
        Assert.Equal(expected, board.Figures[1].Damage);
        Assert.Equal(1, board.Figures[2].Damage);
        Assert.Equal(0, board.Figures[3].Damage);
    }

    [Fact]
    public async Task DefeatedFigureRollsOnceFromItsLastFootprint()
    {
        var room = await Create("""
            {
              "id":"burst","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["figure.defeated"],
              "conditions":{"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"defeat.figure"}},
              "operations":[
                {"type":"roll","dice":["training"],"storeAs":"burst","visibility":"all"},
                {"type":"forEachTarget","target":{"kind":"range","anchor":"defeat.origin","range":1,"objectKind":"figure"},
                 "limit":16,"operations":[{"type":"damage","amount":{"ref":"burst.damage"}}]}
              ]
            }
            """);
        var board = room.Board;
        var source = Figure("source", 1, 1) with { W = 2, Health = 1 };
        board.Figures.AddRange([source, Figure("one", 1, 2), Figure("two", 3, 1), Figure("far", 5, 1)]);
        var rules = Batch(room, new("defeat"));

        FigureDamage.ApplyDamage(rules, source.Id, 1);
        rules.Drain();

        Assert.Null(board.Figures[0].X);
        Assert.Single(board.Rolls);
        Assert.Equal([0, 2, 2, 0], board.Figures.Select(figure => figure.Damage));
    }

    [Fact]
    public async Task RoundStartTestsOnlyHeroesInTheConfiguredRegion()
    {
        var region = new StoryRegion("rough-ground", "崎岖地带", null, [[1, 1], [2, 1]], null);
        var room = await Create("""
            {"id":"weather","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
             "mode":"triggered","timing":["round.start"],
             "operations":[{"type":"forEachTarget","target":{"kind":"region","selector":"rough-ground","objectKind":"hero"},
               "limit":16,"operations":[{"type":"test","attribute":"training","difficulty":2,
                 "onFailure":[{"type":"damage","amount":1}]}]}]}
            """, regions: [region]);
        var board = room.Board;
        board.Figures.AddRange([Figure("inside", 1, 1, "p2"), Figure("outside", 4, 1, "p2"), Figure("guard", 2, 1)]);
        board.Story!.HeroGroups.UnionWith(["inside", "outside"]);
        var rules = Batch(room, new("weather"));
        EffectRuntime.Enqueue(rules, RuleTiming.RoundStart, "round-start", new(Seat: "p1"));

        rules.Drain();

        Assert.Single(board.Rolls);
        Assert.Equal([1, 0, 0], board.Figures.Select(figure => figure.Damage));
    }

    [Fact]
    public async Task OpeningDoorTestsNearbyFiguresAndResumesEachInOrder()
    {
        var room = await Create("""
            {
              "id":"alarm","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["interact.after"],
              "conditions":{"type":"compare","ref":"interact.targetKind","operator":"eq","value":"door"},
              "target":{"kind":"range","anchor":"interact.origin","range":1,"objectKind":"figure","seat":"p2"},
              "operations":[
                {"type":"forEachTarget","limit":16,"operations":[
                  {"type":"test","attribute":"training","difficulty":2,"onFailure":[
                    {"type":"choose","choiceId":"penalty","source":["confirm"],"required":true,"prompt":"确认未通过"},
                    {"type":"damage","amount":1}
                  ]}
                ]}
              ]
            }
            """, door: true);
        var board = room.Board;
        board.Figures.AddRange([Figure("actor", 1, 1), Figure("a", 0, 1, "p2"),
            Figure("b", 3, 1, "p2"), Figure("far", 5, 1, "p2")]);
        var batch = new RuleBatch("door");
        var rules = Batch(room, batch);
        var input = JsonSerializer.SerializeToElement(new { figureId = "actor", target = new { kind = "door", id = "v:2,1" } });
        new BoardActions(room, board, "p1", new(input), rules).Apply("interact");
        rules.Drain();

        Assert.True(board.Map.Edges[0].Open);
        Assert.Single(board.Rolls);
        var first = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("演习步兵（第 2 行第 1 列） · 确认未通过", first.Prompt);
        Assert.Equal("a", first.View(first.Seat).FigureId);
        Assert.Null(first.View(null).FigureId);
        board = RoundTrip(board);
        batch = RoundTrip(batch);
        room = room with { Board = board };
        rules = Batch(room, batch);
        Assert.Equal(first.Id, batch.Choice?.Id);
        Assert.Equal(first.Prompt, batch.Choice?.Prompt);

        rules.Resolve("confirm");
        rules.Drain();
        var second = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("演习步兵（第 2 行第 4 列） · 确认未通过", second.Prompt);
        Assert.Equal("b", second.View(second.Seat).FigureId);
        Assert.Equal([0, 1, 0, 0], board.Figures.Select(figure => figure.Damage));
        Assert.Equal(2, board.Rolls.Count);

        rules.Resolve("confirm");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal([0, 1, 1, 0], board.Figures.Select(figure => figure.Damage));
        Assert.Equal(2, board.Rolls.Count);
    }

    [Fact]
    public async Task MissionEventCanChooseAVisibleObjectThenUseItsPosition()
    {
        var room = await Create("""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"delivery"},
              "operations":[
                {"type":"choose","choiceId":"box","prompt":"选择物资箱","required":true,
                 "source":{"kind":"context","selector":"mission.token.supplies","objectKind":"token"}},
                {"type":"forEachTarget","target":{"kind":"range","anchor":"choice.box","range":1,"objectKind":"figure"},
                 "limit":16,"operations":[{"type":"recover","resource":"damage","amount":2}]}
              ]
            }
            """);
        var board = room.Board;
        board.Tokens.AddRange([
            new("box", null, "物资箱", null, 3, 1, true, null),
            new("private", null, "隐藏物资箱", null, 0, 1, true, null)
        ]);
        board.Story!.Tokens.Add("box", new("supplies", null));
        board.Story.Tokens.Add("private", new("supplies", "p1"));
        board.Figures.AddRange([Figure("near", 2, 1) with { Damage = 3 }, Figure("far", 5, 1) with { Damage = 3 }]);
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal("box", Assert.Single(choice.Options).Id);
        rules.Resolve("box");
        rules.Drain();
        Assert.Equal([1, 3], board.Figures.Select(figure => figure.Damage));
    }

    [Fact]
    public async Task MissionStartCanRemoveAChosenSupplyCrateWithoutClaimingIt()
    {
        var room = await Create("""
            {
              "id":"clear-supplies","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["mission.start"],
              "operations":[{"type":"removeToken",
               "target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["practice-crate"]}}]
            }
            """, tokenDefs: [new("practice-crate", "物资箱", "#aabbcc", null)]);
        var board = room.Board;
        board.Figures.Add(Figure("guard", 1, 1));
        board.Tokens.AddRange([
            new("box-a", "practice-crate", "物资箱甲", null, 3, 1, true, null),
            new("box-b", "practice-crate", "物资箱乙", null, 4, 1, true, null),
            new("marker", null, "演习标记", null, 5, 1, true, null)
        ]);
        board.Story!.Tokens.Add("box-a", new("supply-a", null));
        board.Story.Tokens.Add("box-b", new("supply-b", null));
        board.Interaction.RetainedSuccesses["box-b"] = new() { ["practice-check"] = 1 };
        var cardsBefore = board.Zones.SelectMany(zone => zone.Cards.Select(card => (zone.Id, card.Id))).ToArray();
        var batch = new RuleBatch("clear-supplies");
        var rules = Batch(room, batch);

        EffectRuntime.Enqueue(rules, RuleTiming.MissionStart, "mission-start");
        rules.Drain();
        Assert.Equal(new[] { "box-a", "box-b" }, Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id));
        rules.Resolve("box-b");
        rules.Drain();

        Assert.Equal(new[] { "box-a", "marker" }, board.Tokens.Select(item => item.Id));
        Assert.Equal(new StoryTokenRemoval("removed", "p1"), board.Story.RemovedTokens["supply-b"]);
        Assert.Empty(board.Interaction.RetainedSuccesses);
        Assert.Equal(0, board.ClaimedSupplyCrates);
        Assert.Equal(cardsBefore, board.Zones.SelectMany(zone => zone.Cards.Select(card => (zone.Id, card.Id))));
    }

    [Theory]
    [InlineData("p1", null, false)]
    [InlineData("p1", "p1", true)]
    [InlineData("p1", "p1", false)]
    [InlineData("p2", "p1", true)]
    [InlineData("p2", "p1", false)]
    [InlineData("p2", "p2", true)]
    [InlineData("p2", "p2", false)]
    [InlineData("p1", "all", false)]
    public async Task TokenChoiceKeepsPrivatePeersOutOfWaitingViewAndPublicLog(string seat, string? peer, bool eligible)
    {
        var unit = $"{seat}-unit-1";
        var room = await Create($$$"""
            {
              "id":"clear-box","schemaVersion":1,"source":{"kind":"unit","ref":"{{{unit}}}"},
              "mode":"triggered","timing":["mission.start"],
              "operations":[{"type":"removeToken",
               "target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["practice-box"]}}]
            }
            """, tokenDefs: [new("practice-box", "木箱", "#aabbcc", null), new("other-box", "木箱", "#ccbbaa", null)]);
        var board = room.Board;
        board.Figures.Add(Figure("guard", 1, 1, seat, unit));
        board.Tokens.Add(new("a", "practice-box", "木箱", null, 3, 1, true, null));
        board.Story!.Tokens.Add("a", new("box-a", null));
        if (peer is not null)
        {
            board.Tokens.Add(new("b", eligible ? "practice-box" : "other-box", "木箱", null, 3, 1, true, null));
            board.Story.Tokens.Add("b", new("box-b", peer == "all" ? null : StoryVisibility.Only(peer)));
        }

        var batch = new RuleBatch("clear-box");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionStart, "mission-start");
        rules.Drain();
        var choice = RoundTrip(Assert.IsType<PendingChoice>(batch.Choice));
        Assert.Equal(seat, choice.Seat);
        var expected = eligible && peer == seat ? new[] { "a", "b" } : ["a"];
        var options = choice.View(seat).Options!;
        Assert.Equal(expected, options.Select(item => item.Id));
        var seesPeer = peer == "all" || peer == seat;
        Assert.StartsWith(seesPeer ? "木箱（第 1 枚） " : "木箱 第", options[0].Label);
        if (options.Length > 1)
            Assert.StartsWith("木箱（第 2 枚） ", options[1].Label);
        var other = choice.View(seat == "p1" ? "p2" : "p1");
        Assert.Null(other.Options);
        Assert.Equal(0, other.OptionCount);
        Assert.Equal(0, choice.View(null).OptionCount);
        rules.Resolve("a");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(new StoryTokenRemoval("removed", seat), board.Story.RemovedTokens["box-a"]);
        Assert.Equal(peer is null ? Array.Empty<string>() : ["b"], board.Tokens.Select(item => item.Id));
        foreach (var viewer in new[] { "p1", "p2" })
        {
            var logs = rules.Story!.Logs.Where(entry => StoryVisibility.Allows(entry.Audience, viewer)).ToArray();
            Assert.Equal(peer == "all" ? "移除标记物 木箱（第 1 枚）" : "移除标记物 木箱",
                Assert.Single(logs, entry => entry.Type == "token.remove").Text);
            if (peer != "all")
                Assert.DoesNotContain(logs, entry => entry.Text.Contains("第 1 枚") || entry.Text.Contains("第 2 枚"));
        }
    }

    [Theory]
    [InlineData("damageable", "")]
    [InlineData("figure", """, "nearToken":{"defIds":["beacon"],"range":1}""")]
    [InlineData("figure", "")]
    public async Task OnlyPublicFigureRulesCanSkipConfirmation(string kind, string filter)
    {
        var room = await Create($$$"""
            {
              "id":"training-hit","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["mission.start"],
              "operations":[{"type":"damage","amount":1,
               "target":{"kind":"playerChoice","objectKind":"{{{kind}}}"{{{filter}}}}}]
            }
            """);
        var board = room.Board;
        board.Figures.Add(Figure("guard", 1, 1));
        board.Tokens.Add(new("signal", "beacon", "信标", null, 1, 0, true, null));
        board.Story!.Tokens.Add("signal", new("signal", "p1"));
        var batch = new RuleBatch("training");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionStart, "mission-start");
        rules.Drain();
        var automatic = kind == "figure" && filter.Length == 0;
        if (!automatic)
        {
            var choice = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal(0, choice.View("p2").OptionCount);
            rules.Resolve("guard");
            rules.Drain();
        }
        Assert.Null(batch.Choice);
        Assert.Equal(1, Assert.Single(board.Figures).Damage);
        foreach (var viewer in new[] { "p1", "p2" })
        {
            var logs = rules.Story!.Logs.Where(entry => StoryVisibility.Allows(entry.Audience, viewer));
            Assert.Equal(automatic ? 1 : 0, logs.Count(entry => entry.Text.Contains("选择了「演习步兵」")));
        }
    }

    [Fact]
    public async Task CandidateFiguresCanBeFilteredByDistanceToAnyVisibleMatchingToken()
    {
        var room = await Create("""
            {
              "id":"pick-signal-target","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"delivery"},
              "operations":[
                {"type":"choose","choiceId":"nearby","required":true,"prompt":"选择信标旁的棋子",
                 "source":{"kind":"playerChoice","objectKind":"figure","nearToken":{"defIds":["beacon"],"range":1}}},
                {"type":"damage","target":{"kind":"context","selector":"choice.nearby"},"amount":1}
              ]
            }
            """);
        var board = room.Board;
        board.Tokens.AddRange([
            new("first", "beacon", "信标", null, 0, 0, true, null),
            new("second", "beacon", "信标", null, 5, 0, true, null),
            new("private", "beacon", "信标", null, 0, 2, true, null),
            new("face-down", "beacon", "信标", null, 6, 2, false, null),
            new("other", "crate", "物资箱", null, 2, 2, true, null)
        ]);
        board.Story!.Tokens.Add("private", new("private-beacon", "p1"));
        board.Figures.AddRange([
            Figure("same-cell", 0, 0),
            Figure("large-base", 3, 0) with { W = 2 },
            Figure("near-second", 6, 0),
            Figure("near-private", 0, 2),
            Figure("near-face-down", 6, 2),
            Figure("near-wrong-def", 2, 2)
        ]);
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal(["large-base", "near-second", "same-cell"], choice.Options.Select(option => option.Id));
        Assert.Equal(0, choice.View("p1").OptionCount);
        rules.Resolve("large-base");
        rules.Drain();

        Assert.Equal(1, board.Figures.Single(figure => figure.Id == "large-base").Damage);
    }

    [Theory]
    [InlineData(false, 0, 1)]
    [InlineData(true, 2, 1)]
    [InlineData(false, 0, 2)]
    [InlineData(true, 2, 2)]
    public async Task ChosenSpaceBlastCanIncludeCenterAndStillExcludeSource(bool includeCenter, int centerDamage, int radius)
    {
        var centerArgument = includeCenter ? ",\"includeCenter\":true" : "";
        var room = await Create($$$"""
            {
              "id":"parting-burst","schemaVersion":1,
              "source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["round.end"],
              "operations":[
                {"type":"roll","dice":["training"],"storeAs":"burst","visibility":"all"},
                {"type":"choose","choiceId":"center","required":true,"prompt":"选择中心格",
                 "source":{"kind":"range","objectKind":"space","anchor":"source.figure","range":3}},
                {"type":"blast","target":{"kind":"context","selector":"choice.center","objectKind":"space"},
                 "radius":{{{radius}}},"amount":{"ref":"burst.damage"},"excludeRef":"source.figure"{{{centerArgument}}}
                }
              ]
            }
            """);
        room.Board.Figures.AddRange([
            Figure("source", 0, 0),
            Figure("center", 1, 0, "p2"),
            Figure("nearby", 2, 0, "p2")
        ]);
        room.Board.Tokens.AddRange([
            new("center-crate", "crate", "补给箱", null, 1, 0, true, null) { Health = 3, Damage = 0 },
            new("nearby-crate", "crate", "补给箱", null, 1, 1, true, null) { Health = 3, Damage = 0 }
        ]);
        var batch = new RuleBatch("parting-burst");
        var rules = Batch(room, batch);

        EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, "round-end", new(Seat: "p1", FigureId: "source"));
        rules.Drain();

        Assert.NotNull(batch.Choice);
        var center = Assert.Single(batch.Choice!.Options!, option => option.Id == "cell:1:0");
        rules.Resolve(center.Id);
        rules.Drain();

        Assert.Equal(0, room.Board.Figures.Single(figure => figure.Id == "source").Damage);
        Assert.Equal(centerDamage, room.Board.Figures.Single(figure => figure.Id == "center").Damage);
        Assert.Equal(2, room.Board.Figures.Single(figure => figure.Id == "nearby").Damage);
        Assert.Equal(centerDamage, room.Board.Tokens.Single(token => token.Id == "center-crate").Damage);
        Assert.Equal(2, room.Board.Tokens.Single(token => token.Id == "nearby-crate").Damage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlastCountsFromTheSelectedBlockingCellOnly(bool massive)
    {
        var room = await Create("""
            {"id":"burst","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
             "mode":"triggered","timing":["round.end"],"operations":[
               {"type":"blast","target":{"kind":"self"},"radius":4,"amount":1}]}
            """);
        room.Board.Map.Terrain[1] = ".#.#...";
        room.Board.Map.Terrain[0] = "...#...";
        room.Board.Map.Terrain[2] = "...#...";
        room.Board.Figures.AddRange([Figure("center", 1, 1), Figure("near", 2, 1, "p2", "p2-unit-1"),
            Figure("far", 4, 1, "p2", "p2-unit-1")]);
        if (massive)
        {
            var units = room.Package.Units;
            var index = Array.FindIndex(units, unit => unit.Id == "p1-unit-1");
            units[index] = units[index] with { Massive = true };
        }
        else
            room.Board.Effects.Stats.Add(new("center", "mobile", 1, "round", "1"));
        var rules = Batch(room, new RuleBatch("burst"));
        EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, "round-end", new(Seat: "p1", FigureId: "center"));
        rules.Drain();
        Assert.Equal(1, room.Board.Figures.Single(f => f.Id == "near").Damage);
        Assert.Equal(0, room.Board.Figures.Single(f => f.Id == "far").Damage);
    }

    [Fact]
    public async Task BlastCanUseSourceFigureSpaceWithoutSearchingPlayableSpaces()
    {
        var room = await Create("""
            {
              "id":"source-space-burst","schemaVersion":1,
              "source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["round.end"],
              "operations":[
                {"type":"blast","target":{"kind":"context","selector":"source.figure","objectKind":"space"},
                 "radius":1,"amount":2,"excludeRef":"source.figure"}
              ]
            }
            """);
        room.Board.Figures.AddRange([
            Figure("source", 0, 0),
            Figure("adjacent", 1, 0, "p2"),
            Figure("far", 3, 0, "p2")
        ]);
        var rules = Batch(room, new RuleBatch("source-space-burst"));

        EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, "round-end", new(Seat: "p1", FigureId: "source"));
        rules.Drain();

        Assert.Equal(2, room.Board.Figures.Single(figure => figure.Id == "adjacent").Damage);
        Assert.Equal(0, room.Board.Figures.Single(figure => figure.Id == "far").Damage);
    }

    [Theory]
    [InlineData("second", 1)]
    [InlineData("@skip", 3)]
    public async Task MissionEventCanChooseTwoDistinctFigures(string secondOption, int secondDamage)
    {
        var room = await Create("""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"delivery"},
              "operations":[
                {"type":"choose","choiceId":"first","required":true,"prompt":"选第一名步兵",
                 "source":{"kind":"playerChoice","seat":"p1","objectKind":"figure","limit":1}},
                {"type":"choose","choiceId":"second","excludeChoiceId":"first","required":false,"prompt":"选第二名步兵",
                 "source":{"kind":"playerChoice","seat":"p1","objectKind":"figure","limit":1}},
                {"type":"recover","target":{"kind":"context","selector":"choice.first"},"resource":"damage","amount":2},
                {"type":"recover","target":{"kind":"context","selector":"choice.second"},"resource":"damage","amount":2}
              ]
            }
            """);
        room.Board.Figures.AddRange([
            Figure("first", 1, 1) with { Damage = 3 },
            Figure("second", 2, 1) with { Damage = 3 }
        ]);
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();

        Assert.Equal("first", Assert.Single(Assert.IsType<PendingChoice>(batch.Choice).Options).Id);
        batch = RoundTrip(batch);
        rules = Batch(room, batch);
        rules.Resolve("first");
        rules.Drain();
        Assert.Equal(["second", "@skip"], Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id));

        rules.Resolve(secondOption);
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal([1, secondDamage], room.Board.Figures.Select(figure => figure.Damage));
    }

    [Theory]
    [InlineData(1, 1, "@skip", 2)]
    [InlineData(1, 1, "cell:3:1", 3)]
    [InlineData(2, 1, null, 2)]
    [InlineData(1, 2, null, 2)]
    public async Task PushCanBeSkippedAndApplyOnlyToChosenSingleSpaceFigure(
        int width, int height, string? destination, int finalX)
    {
        var room = await Create("""
            {
              "id":"training-push","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "operations":[
                {"type":"choose","choiceId":"nearby","required":true,"prompt":"选择相邻棋子",
                 "source":{"kind":"playerChoice","objectKind":"figure","range":1,"relation":"enemy"}},
                {"type":"move","mode":"push","points":1,"optional":true,
                 "target":{"kind":"context","selector":"choice.nearby","objectKind":"figure","baseSize":{"w":1,"h":1}},
                 "destination":{"kind":"playerChoice","objectKind":"space"}},
                {"type":"damage","target":{"kind":"context","selector":"choice.nearby"},"amount":1}
              ]
            }
            """);
        room.Board.Figures.AddRange([
            Figure("source", 1, 1),
            Figure("target", 2, 1, "p2", "p2-unit-1") with { W = width, H = height }
        ]);
        var batch = new RuleBatch("training-push");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "source", new(FigureId: "source"));
        rules.Drain();

        Assert.Equal("target", Assert.Single(Assert.IsType<PendingChoice>(batch.Choice).Options).Id);
        rules.Resolve("target");
        rules.Drain();

        if (destination is not null)
        {
            var options = Assert.IsType<PendingChoice>(batch.Choice).Options;
            Assert.Contains(options, option => option.Id == "@skip");
            Assert.Contains(options, option => option.Id == "cell:3:1");
            rules.Resolve(destination);
            rules.Drain();
        }
        Assert.Null(batch.Choice);
        var target = room.Board.Figures.Single(figure => figure.Id == "target");
        Assert.Equal(finalX, target.X);
        Assert.Equal(1, target.Damage);
    }

    [Theory]
    [InlineData("cell:2:0", 0, 0)]
    [InlineData("@skip", 1, 1)]
    public async Task TokenPushResumesWithLegalCellsAndContinuesFromTheResult(string option, int finalY, int damage)
    {
        var room = await Create("""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "operations":[
                {"type":"choose","choiceId":"box","required":true,"prompt":"选物资箱",
                 "source":{"kind":"playerChoice","objectKind":"token"}},
                {"type":"pushToken","spaces":1,
                 "target":{"kind":"context","selector":"choice.box","objectKind":"token"}},
                {"type":"damage","amount":1,
                 "target":{"kind":"range","anchor":"choice.box","range":1,"objectKind":"figure","limit":1}}
              ]
            }
            """);
        var board = room.Board;
        board.Map = board.Map with
        {
            Edges = [new("v:2,0", "wall", false), new("v:2,1", "wall", false), new("v:2,2", "wall", false)]
        };
        board.Tokens.AddRange([
            new("private", null, "隐藏物资箱", null, 0, 1, true, null),
            new("box", null, "物资箱", null, 2, 1, true, null) { Health = 3, Damage = 1 }
        ]);
        board.Story!.Tokens.Add("private", new("supplies", "p1"));
        board.Story.Tokens.Add("box", new("supplies", null));
        board.Figures.Add(Figure("target", 2, 2));
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();

        Assert.Equal("box", Assert.Single(Assert.IsType<PendingChoice>(batch.Choice).Options).Id);
        rules.Resolve("box");
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Contains(choice.Options, candidate => candidate.Id == "cell:2:0");
        Assert.DoesNotContain(choice.Options, candidate => candidate.Id is "cell:1:1" or "cell:2:2" or "cell:4:1");
        Assert.Equal(1, board.Tokens.Single(token => token.Id == "box").Y);

        batch = RoundTrip(batch);
        rules = Batch(room, batch);
        rules.Resolve(option);
        rules.Drain();

        Assert.Null(batch.Choice);
        var box = board.Tokens.Single(token => token.Id == "box");
        Assert.Equal((2, finalY, 3, 1), (box.X, box.Y, box.Health, box.Damage));
        Assert.Equal(1, board.Tokens.Single(token => token.Id == "private").Y);
        Assert.Equal(damage, Assert.Single(board.Figures).Damage);
    }

    [Theory]
    [InlineData("public", true)]
    [InlineData("unit", true)]
    [InlineData("hidden", false)]
    [InlineData("private", false)]
    [InlineData("carried", false)]
    [InlineData("marker", false)]
    public async Task StoryAndEmptySpaceChoicesAgreeOnOccupancy(string mode, bool occupied)
    {
        var room = await Create("""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "operations":[{"type":"choose","choiceId":"spot","prompt":"选择空格","required":true,
                "source":{"kind":"playerChoice","objectKind":"space","emptySpaceOnly":true}}]
            }
            """, regions: [new("pad", "出口", null, [[2, 1]], null)], tokenDefs: [
                new("guide", "向导", null, null) { NeutralFigure = true, TransparentToSight = true },
                new("sign", "路标", null, null)]);
        var board = room.Board;
        board.Tokens.Add(new("exit", "sign", "路标", null, 2, 1, true, null));
        board.Story!.Tokens.Add("exit", new("sign", null));
        if (mode == "unit")
            board.Figures.Add(Figure("guard", 2, 1));
        else if (mode != "marker")
        {
            board.Tokens.Add(new("guest", "guide", "向导", null, 2, 1, mode != "hidden", null));
            board.Story.Tokens.Add("guest", new("guide", mode == "private" ? "p1" : null));
            if (mode == "carried")
            {
                board.Figures.Add(Figure("guard", 3, 1));
                board.Interaction.Carriers.Add("guest", "guard");
            }
        }

        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();
        var ids = Assert.IsType<PendingChoice>(batch.Choice).Options.Select(item => item.Id).ToArray();
        Assert.Contains("cell:1:1", ids);
        Assert.Equal(!occupied, ids.Contains("cell:2:1"));
        Assert.Equal(occupied, StoryEngine.MatchesBoard(room, board, new("occupied") { Refs = ["sign"] }));
        Assert.Equal(occupied, StoryEngine.MatchesBoard(room, board, new("occupied") { RegionId = "pad" }));
    }

    [Theory]
    [InlineData("~", null, true, false)]
    [InlineData("~", null, false, true)]
    [InlineData(".", "p1", true, false)]
    [InlineData(".", "p2", true, true)]
    public async Task TokenMovementPaysTerrainAndEnemyCosts(string terrain, string? occupant, bool byPoints, bool canReach)
    {
        var cost = byPoints ? "\"movementSeat\":\"p2\"," : "";
        var room = await Create($$$"""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "operations":[{"type":"pushToken","spaces":2,{{{cost}}}
                "target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["guide"]}}]
            }
            """, tokenDefs: [new("guide", "向导", "#aabbcc", null) { NeutralFigure = true }]);
        var board = room.Board;
        board.Map.Terrain[0] = board.Map.Terrain[2] = "#######";
        board.Map.Terrain[1] = $"...{terrain}...";
        board.Tokens.Add(new("guide-1", "guide", "向导", null, 2, 1, true, null));
        board.Tokens.Add(new("guide-2", "guide", "向导", null, 1, 1, true, null));
        if (occupant is not null)
            board.Figures.Add(Figure("unit", 3, 1, occupant));
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();
        rules.Resolve("guide-1");
        rules.Drain();

        var ids = Assert.IsType<PendingChoice>(batch.Choice).Options.Select(item => item.Id).ToArray();
        Assert.Contains("cell:0:1", ids);
        Assert.DoesNotContain("cell:1:1", ids);
        Assert.Equal(occupant is null, ids.Contains("cell:3:1"));
        Assert.Equal(canReach, ids.Contains("cell:4:1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TokenPushCanExcludeVisibleMatchingGroundDestinations(bool excludeSameDef)
    {
        var room = await Create($$$"""
            {
              "id":"delivery","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "operations":[
                {"type":"pushToken","spaces":4,"allowOccupied":true,
                 "excludeSameDef":{{{JsonSerializer.Serialize(excludeSameDef)}}},
                 "target":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["practice-crate"]}}
              ]
            }
            """, tokenDefs: [new("practice-crate", "物资箱", "#aabbcc", null)]);
        var board = room.Board;
        var box = new TokenView("box", "practice-crate", "物资箱", null, 0, 1, true, null);
        board.Tokens.AddRange([
            box,
            box with { Id = "other", X = 1 },
            box with { Id = "private", X = 2 },
            box with { Id = "down", X = 3, FaceUp = false },
            box with { Id = "carried", X = 4 },
            box with { Id = "different", DefId = null, Y = 0 }
        ]);
        board.Story!.Tokens.Add("private", new("supplies", "p1"));
        board.Figures.Add(Figure("carrier", 4, 1));
        board.Interaction.Carriers["carried"] = "carrier";
        var batch = new RuleBatch("delivery");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();

        var targets = Assert.IsType<PendingChoice>(batch.Choice).Options;
        Assert.Equal(2, targets.Length);
        Assert.Equal(new Cell(0, 1), targets.Single(item => item.Id == "box").Cell);
        Assert.NotEqual(targets[0].Label, targets[1].Label);
        rules.Resolve("box");
        rules.Drain();

        var ids = Assert.IsType<PendingChoice>(batch.Choice).Options.Select(item => item.Id).ToArray();
        Assert.Equal(!excludeSameDef, ids.Contains("cell:1:1"));
        Assert.Contains("cell:0:0", ids);
        Assert.Contains("cell:2:1", ids);
        Assert.Contains("cell:3:1", ids);
        Assert.Contains("cell:4:1", ids);
        Assert.DoesNotContain("cell:5:1", ids);
        rules.Resolve("cell:4:1");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(4, board.Tokens.Single(item => item.Id == "box").X);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 4)]
    public async Task TokenPushUsesStoredTestSuccesses(int successes, int finalX)
    {
        var room = await Create("""
            {
              "id":"shift-supplies","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["activation.start"],
              "operations":[
                {"type":"test","attribute":"training","difficulty":1,"target":{"kind":"self"},
                 "storeAs":"successes"},
                {"type":"pushToken","spaces":{"ref":"successes"},
                 "target":{"kind":"range","anchor":"source.figure","range":1,"objectKind":"token"}},
                {"type":"damage","amount":1,"target":{"kind":"self"}}
              ]
            }
            """, trainingSuccesses: successes);
        var board = room.Board;
        board.Figures.Add(Figure("actor", 1, 1));
        board.Tokens.Add(new("box", null, "物资箱", null, 2, 1, true, null));
        var batch = new RuleBatch("shift-supplies");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "actor", new(FigureId: "actor"));
        rules.Drain();

        if (successes > 0)
        {
            var choice = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Contains(choice.Options, option => option.Id == "cell:4:1");
            Assert.DoesNotContain(choice.Options, option => option.Id == "cell:5:1");
            Assert.Equal(0, Assert.Single(board.Figures).Damage);
            batch = RoundTrip(batch);
            rules = Batch(room, batch);
            rules.Resolve("cell:4:1");
            rules.Drain();
        }

        Assert.Null(batch.Choice);
        Assert.Single(board.Rolls);
        Assert.Equal(finalX, Assert.Single(board.Tokens).X);
        Assert.Equal(1, Assert.Single(board.Figures).Damage);
    }

    private static async Task<RoomState> RegionPushRoom(string[] terrain, int[][] interior, int[][] region,
        FigureView mover, EdgeDef[]? edges = null)
    {
        var room = await Create("""
            {"id":"clear-yard","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
             "mode":"triggered","timing":["mission.event"],"operations":[
               {"type":"forEachTarget","target":{"kind":"region","selector":"yard","objectKind":"figure","seat":"p1"},
                "limit":4,"operations":[{"type":"pushOutsideRegion","regionId":"yard"},{"type":"damage","amount":1}]}]}
            """, regions: [new("yard", "场地", null, region, null)]);
        room.Board.Map = room.Board.Map with
        {
            Width = terrain[0].Length, Height = terrain.Length, Terrain = terrain,
            InteriorCells = interior, Edges = edges ?? []
        };
        room.Board.Figures.Add(mover);
        var units = room.Package.Units.Select(unit => unit.Id == mover.UnitDefId ? unit with { Massive = true } : unit);
        return room with { Package = room.Package with { Units = units.ToArray() } };
    }

    [Theory]
    [InlineData("door", true)]
    [InlineData("door", false)]
    [InlineData("wall", false)]
    public async Task ForcedRegionExitCanTurnThroughInteriorButNotCrossSealedEdges(string edge, bool open)
    {
        // 两格宽的弯廊。直走过不了弯，整块底座也不能停在门内。
        var mover = Figure("truck", 0, 5) with { W = 2, H = 3 };
        var room = await RegionPushRoom(["____..", "____..", "____..", "......", "......", "..____", "..____", "..____"],
            [.. from y in new[] { 3, 4 } from x in Enumerable.Range(0, 6) select new[] { x, y }],
            [[0,5],[1,5],[0,6],[1,6],[0,7],[1,7]], mover, [new("h:4,3", edge, open)]);
        var ordinary = ActionEngine.Movement(room, room.Board, mover);
        Assert.Empty(ordinary.ClosestPushPaths([new(0, 5)]));
        Assert.False(ordinary.CanPlaceAt(new(0, 4)));
        Assert.False(ordinary.ValidatePath([new(0, 4)], 5).IsLegal);
        var batch = new RuleBatch("clear-yard");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p2"));
        if (!open)
        {
            Assert.Contains("没有可推离", Assert.Throws<OperationError>(() => rules.Drain()).Message);
            return;
        }
        rules.Drain();
        Assert.Null(batch.Choice);
        var truck = Assert.Single(room.Board.Figures);
        Assert.Equal((4, 0, 2, 3, 1), (truck.X, truck.Y, truck.W, truck.H, truck.Damage));
        Assert.Contains(rules.RegionMovement!.Footprints!, step => step.W == 3 && step.H == 2);
        var report = Assert.Single(rules.Story?.Logs ?? rules.Logs, log => log.Movement is not null).Movement!;
        Assert.Equal("push", report.Mode);
        Assert.Equal(0, report.Cost);
        Assert.Contains(report.Path, step => step.W == 3 && step.H == 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForcedRegionExitPrefersOrdinaryRouteThenOffersAllNearestLegalBases(bool ordinaryRoute)
    {
        var mover = Figure("truck", 3, 0) with { W = 2, H = 2 };
        var room = await RegionPushRoom([".........", "........."],
            ordinaryRoute ? [[2,1]] : [[2,1],[5,1]],
            ordinaryRoute ? [[3,0],[4,0],[5,0],[6,0]] : [[3,0],[4,0]], mover);
        var batch = new RuleBatch("clear-yard");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p2"));
        rules.Drain();
        if (!ordinaryRoute)
        {
            var choice = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal("p1", choice.Seat);
            Assert.Equal([new Cell(0, 0), new Cell(6, 0)], choice.Options.Select(option => option.Cell!.Value));
            rules.Resolve(choice.Options[0].Id);
            rules.Drain();
        }
        Assert.Null(batch.Choice);
        var truck = Assert.Single(room.Board.Figures);
        Assert.Equal((ordinaryRoute ? 7 : 0, 0, 1), (truck.X, truck.Y, truck.Damage));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForcedRegionExitChecksEveryOccupiedCellAndStillBlocksAnotherMassive(bool massive)
    {
        var mover = Figure("truck", 3, 0) with { W = 2, H = 2 };
        var room = await RegionPushRoom(["........", "........"], [[2,1],[5,1]], [[3,0],[4,0]], mover);
        // 左边落点的右下格有人。右边路上若是另一台巨型，就不能过去。
        room.Board.Figures.Add(Figure("left", 1, 1, "p2", "p2-unit-1"));
        room.Board.Figures.Add(Figure("right", 5, 0, "p2", massive ? "p1-unit-1" : "p2-unit-1"));
        var batch = new RuleBatch("clear-yard");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p2"));
        if (massive)
        {
            Assert.Contains("没有可推离", Assert.Throws<OperationError>(() => rules.Drain()).Message);
            return;
        }
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(6, room.Board.Figures.Single(f => f.Id == mover.Id).X);
    }

    [Fact]
    public async Task ForcedRegionExitCanTurnANonMassiveBaseBetweenStaggeredBarriers()
    {
        var room = await Create("""
            {"id":"clear-yard","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
             "mode":"triggered","timing":["mission.event"],"operations":[
               {"type":"forEachTarget","target":{"kind":"region","selector":"yard","objectKind":"figure"},
                "limit":4,"operations":[{"type":"pushOutsideRegion","regionId":"yard"}]}]}
            """, regions: [new("yard", "场地", null, [[0,0],[1,0],[2,0],[3,0],[4,0],[2,1],[3,1],[4,1]], null)]);
        room.Board.Map = room.Board.Map with
        {
            Width = 5, Height = 2, Terrain = [".....", "....."],
            Edges = [new("v:2,0", "blocking", false), new("v:3,1", "blocking", false)]
        };
        var cart = Figure("cart", 3, 0) with { W = 2 };
        room.Board.Figures.Add(cart);
        var movement = ActionEngine.Movement(room, room.Board, cart);
        Assert.Empty(movement.ClosestPushPaths([new(2, 0), new(3, 0), new(4, 0), new(2, 1), new(3, 1), new(4, 1)]));
        var rules = Batch(room, new RuleBatch("clear-yard"));
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p2"));
        rules.Drain();

        var landed = Assert.Single(room.Board.Figures);
        Assert.Equal((0, 1, 2, 1), (landed.X, landed.Y, landed.W, landed.H));
        Assert.Contains(rules.RegionMovement!.Footprints!, step => step.W == 1 && step.H == 2);
    }

    [Fact]
    public async Task ForcedRegionExitDispatchesEveryStepAcrossSeveralLongPaths()
    {
        var room = await RegionPushRoom([new string('.', 22)], [],
            Enumerable.Range(0, 18).Select(x => new[] { x, 0 }).ToArray(), Figure("truck", 0, 0));
        for (var x = 1; x < 4; x++)
            room.Board.Figures.Add(Figure($"guard-{x}", x, 0, unitDefId: "p2-unit-1"));
        var hooks = new RuleHooks();
        var entries = new List<string>();
        hooks.Register(RuleTiming.FigureEnterSpace, RuleHookScope.Mission, 0, "watch-steps",
            (_, trigger) => entries.Add(trigger.Key));
        var batch = new RuleBatch("clear-yard");
        var rules = new RuleBatchContext(room, room.Board, "p1", new StoryEngine(room, room.Board, room.Seq), hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p2"));
        rules.Drain();

        Assert.Null(batch.Choice);
        Assert.Equal([18, 19, 20, 21], room.Board.Figures.Select(f => f.X!.Value).Order());
        Assert.Equal(72, entries.Count);
        Assert.Equal(72, entries.Distinct().Count());
        Assert.Equal(4, RoundTrip(batch).Scheduled.Count(k => k.EffectId == "watch-steps" && !k.SamePushPath));
        Assert.All(room.Board.Figures, f => Assert.Equal(1, f.Damage));
    }

    [Fact]
    public async Task RegionPushOffersOnlyTheNearestLandingsToTheFigureController()
    {
        var room = await Create("""
            {
              "id":"clear-loading-bay","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "operations":[
                {"type":"forEachTarget","target":{"kind":"region","selector":"loading-bay","objectKind":"figure","seat":"p2"},
                 "limit":4,"operations":[{"type":"pushOutsideRegion","regionId":"loading-bay"},{"type":"damage","amount":3}]}
              ]
            }
            """, regions: [new("loading-bay", "装卸区", null, [[2, 1], [3, 1]], null)]);
        room.Board.Figures.Add(Figure("cart", 2, 1, "p2", "p2-unit-1") with { W = 2 });
        var batch = new RuleBatch("clear-loading-bay");
        var rules = Batch(room, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.MissionEvent, "supplies", new(Seat: "p1"));
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal([new Cell(2, 0), new Cell(2, 2)], choice.Options.Select(option => option.Cell!.Value));
        Assert.Equal(0, Assert.Single(room.Board.Figures).Damage);
        rules.Resolve("cell:2:2");
        rules.Drain();

        Assert.Null(batch.Choice);
        var cart = Assert.Single(room.Board.Figures);
        Assert.Equal((2, 2, 2, 1, 3), (cart.X, cart.Y, cart.W, cart.H, cart.Damage));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task TokenStepsOfferOptionalPlacementOnlyAfterMoving(bool move, bool place)
    {
        var room = await Create("""
            {
              "id":"relay","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
              "mode":"activated","timing":["effect.activate"],"limits":{"perActivation":1},
              "conditions":{"type":"sourceControlsToken","ref":"switch"},
              "operations":[{"type":"pushToken","spaces":1,"ignoreTerrain":true,"allowOccupied":true,
                "target":{"kind":"context","objectKind":"token","selector":"mission.token.cart"},
                "onMoved":[{"type":"forEachTarget","limit":12,
                  "target":{"kind":"adjacent","anchor":"mission.token.cart","objectKind":"figure","seat":"p1"},
                  "operations":[{"type":"place","optional":true,
                    "destination":{"kind":"region","selector":"bay","objectKind":"space"}}]},
                  {"type":"pushToken","spaces":1,"ignoreTerrain":true,
                    "target":{"kind":"context","objectKind":"token","selector":"mission.token.cart"}}]}]
            }
            """, regions: [new("bay", "装卸区", null, [[6, 1]], null)]);
        var board = room.Board;
        board.Map = board.Map with
        {
            Terrain = [".._....", "...x...", "...#..."],
            Edges = [new("v:2,1", "wall", false), new("h:2,2", "door", false)]
        };
        board.Tokens.AddRange([new("panel", null, "开关", null, 0, 1, true, null),
            new("marker", null, "推车", null, 2, 1, true, null)]);
        board.Story!.Tokens.Add("panel", new("switch", null));
        board.Story.Tokens.Add("marker", new("cart", null));
        var actor = Figure("leader", 0, 0);
        board.Figures.AddRange([actor, Figure("passenger", 4, 1), Figure("guard", 1, 1, "p2", "p2-unit-1")]);
        board.Groups.Add(new(actor.GroupId, actor.Owner, actor.UnitDefId, actor.Label, false, [actor.Id]));
        board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 2, []) { Id = "step" };
        bool Offered() => EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)).Any(o => o.Enabled);
        Assert.False(Offered());
        board.Figures[2] = Figure("ally", 1, 1);
        board.Figures[0] = actor with { X = 5 };
        Assert.False(Offered());
        board.Figures[0] = actor;
        board.Tokens[0] = board.Tokens[0] with { FaceUp = false };
        Assert.False(Offered());
        board.Tokens[0] = board.Tokens[0] with { FaceUp = true };
        var action = Assert.Single(EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)));
        Assert.True(action.Enabled);
        var batch = new RuleBatch("relay");
        var rules = Batch(room, batch);
        EffectRuntime.Activate(rules, action.Id);
        rules.Drain();
        var first = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("marker", first.View("p1").MovingTokenId);
        Assert.Null(first.View("p2").MovingTokenId);
        Assert.DoesNotContain(first.Options, o => o.Id is "cell:1:1" or "cell:2:0" or "cell:2:2");
        Assert.Contains(first.Options, o => o.Cell == new Cell(3, 2));
        Assert.Contains(first.Options, o => o.Cell == new Cell(3, 1));
        rules.Resolve(move ? "cell:3:1" : "@skip");
        rules.Drain();
        if (move)
        {
            batch = RoundTrip(batch);
            rules = Batch(room, batch);
            var placement = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Null(placement.MovingTokenId);
            Assert.Equal(2, placement.Options.Length);
            Assert.Contains(placement.Options, o => o.Cell == new Cell(6, 1));
            rules.Resolve(place ? "cell:6:1" : "@skip");
            rules.Drain();
            var next = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal("marker", next.MovingTokenId);
            Assert.Equal(place, next.Options.Any(o => o.Cell == new Cell(4, 1)));
            rules.Resolve("@skip");
            rules.Drain();
        }
        Assert.Null(batch.Choice);
        Assert.Equal(move ? 3 : 2, board.Tokens[1].X);
        Assert.Equal(place ? 6 : 4, board.Figures[1].X);
        Assert.Equal(!move, Offered());
    }

    [Fact]
    public async Task OpeningGroupedDoorRequiresClosedDoorInRangeBeforePaying()
    {
        var room = await Create("""
            {
              "id":"open-yard","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"openDoor","target":{"kind":"range","range":2,"anchor":"source.figure","objectKind":"door"}}]
            }
            """, edges: [new("v:2,1", "door", false), new("v:2,2", "door", false), new("v:6,1", "door", false)],
            doors: [new("yard-door", ["v:2,1", "v:2,2"])]);
        var board = room.Board;
        var guard = Figure("guard", 1, 1) with { GroupId = "guards" };
        board.Figures.Add(guard);
        board.Groups.Add(new(guard.GroupId, guard.Owner, guard.UnitDefId, guard.Label, false, [guard.Id]));
        board.Activation = new(guard.GroupId, guard.Owner, guard.Id, 2, []) { Id = "guard-turn" };
        ActionOptionView[] Options() => EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();

        var rules = Batch(room, new RuleBatch("open-yard"));
        EffectRuntime.Activate(rules, Assert.Single(Options()).Id);
        rules.Drain();
        Assert.All(board.Map.Edges.Take(2), edge => Assert.True(edge.Open));
        Assert.False(board.Map.Edges[2].Open);
        Assert.Equal(1, board.Activation.ActionsLeft);

        board.Activation = new(guard.GroupId, guard.Owner, guard.Id, 2, []) { Id = "next-turn" };
        Assert.Empty(Options());
    }

    [Theory]
    [InlineData("door.set")]
    [InlineData("door.restore")]
    public async Task StoryWaitsForTheOwnerToClearTheDoorBeforeTheNextAction(string action)
    {
        var room = await Create("""
            {"id":"open-yard","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
             "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
             "operations":[{"type":"closeDoor","target":{"kind":"range","range":3,"anchor":"source.figure","objectKind":"door"}}]}
            """, edges: [new("v:2,1", "door", true), new("v:2,2", "door", true), new("v:4,1", "door", true)],
            doors: [new("yard", ["v:2,1", "v:2,2"]), new("exit", ["v:4,1"])],
            events: [new("lock", "封门", null, new("manual"), null, "manual", null, null, null,
                [new(action) { DoorId = "yard", State = "closed" }, new("door.set") { DoorId = "exit", State = "closed" }])]);
        var board = room.Board;
        board.Figures.Add(Figure("cart", 1, 1, "p2", "p2-unit-1") with { W = 2 });
        var hooks = new RuleHooks();
        StoryBatch.Register(hooks);
        RuleBatchContext Begin(RuleBatch batch) => new(room, board, "p1", new StoryEngine(room, board, room.Seq), hooks, batch);
        var batch = new RuleBatch("lock");
        var rules = Begin(batch);
        rules.Story!.Trigger("lock", default);
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal([new Cell(1, 0), new Cell(0, 1), new Cell(2, 1)], choice.Options.Select(option => option.Cell!.Value));
        Assert.All(board.Map.Edges, edge => Assert.True(edge.Open));
        batch = RoundTrip(batch);
        rules = Begin(batch);
        rules.Resolve("cell:2:1");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.All(board.Map.Edges, edge => Assert.False(edge.Open));
        var cart = Assert.Single(board.Figures);
        Assert.Equal((2, 1), (cart.X, cart.Y));
    }

    [Fact]
    public async Task ClosingGroupedDoorOffersOnlyOpenDoorsAndLetsTheDisplacedFiguresControllerChoose()
    {
        var room = await Create("""
            {
              "id":"secure-yard","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies","activationActor":true},
              "mode":"activated","timing":["effect.activate"],"cost":{"type":"action","amount":1},
              "operations":[{"type":"closeDoor","target":{"kind":"range","range":3,"anchor":"source.figure","objectKind":"door"}}]
            }
            """, edges: [new("v:2,0", "wall", false), new("v:2,1", "door", true), new("v:2,2", "door", true),
                new("v:4,1", "door", false)], doors: [new("yard-door", ["v:2,1", "v:2,2"])]);
        var board = room.Board;
        var guard = Figure("guard", 3, 0) with { GroupId = "guards" };
        board.Figures.AddRange([guard, Figure("cart", 1, 1, "p2", "p2-unit-1") with { W = 2 }]);
        board.Groups.Add(new(guard.GroupId, guard.Owner, guard.UnitDefId, guard.Label, false, [guard.Id]));
        board.Activation = new(guard.GroupId, guard.Owner, guard.Id, 2, []) { Id = "guard-turn" };
        ActionOptionView[] Options() => EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();

        var action = Assert.Single(Options());
        var batch = new RuleBatch("close-yard");
        var rules = Batch(room, batch);
        EffectRuntime.Activate(rules, action.Id);
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal([new Cell(0, 1), new Cell(2, 1)], choice.Options.Select(option => option.Cell!.Value));
        Assert.Equal(2, board.Map.Edges.Count(edge => edge.Open));
        Assert.Equal(1, board.Activation.ActionsLeft);

        batch = RoundTrip(batch);
        rules = Batch(room, batch);
        rules.Resolve("cell:0:1");
        rules.Drain();

        Assert.Null(batch.Choice);
        Assert.All(board.Map.Edges, edge => Assert.False(edge.Open));
        var cart = board.Figures.Single(figure => figure.Id == "cart");
        Assert.Equal((0, 1, 2, 1), (cart.X, cart.Y, cart.W, cart.H));
        Assert.Equal(1, board.Activation.ActionsLeft);
        Assert.Empty(Options());
    }

    [Fact]
    public async Task ChosenHeroesRecoverUsingTheirOwnCurrentEndurance()
    {
        var room = await Create("""
            {
              "id":"recovery-drill","schemaVersion":1,"source":{"kind":"scenario","ref":"supplies"},
              "mode":"triggered","timing":["mission.event"],
              "conditions":{"type":"compare","ref":"mission.eventId","operator":"eq","value":"delivery"},
              "operations":[
                {"type":"choose","choiceId":"first","required":true,"prompt":"选第一名队员",
                 "source":{"kind":"playerChoice","seat":"p2","objectKind":"hero"}},
                {"type":"choose","choiceId":"second","excludeChoiceId":"first","required":true,"prompt":"选第二名队员",
                 "source":{"kind":"playerChoice","seat":"p2","objectKind":"hero"}},
                {"type":"forEachTarget","target":{"kind":"context","selector":"choice.first","objectKind":"hero"},
                 "limit":1,"operations":[{"type":"recover","resource":"strainThenDamage","amount":{"ref":"iteration.target.endurance"}}]},
                {"type":"forEachTarget","target":{"kind":"context","selector":"choice.second","objectKind":"hero"},
                 "limit":1,"operations":[{"type":"recover","resource":"strainThenDamage","amount":{"ref":"iteration.target.endurance"}}]}
              ]
            }
            """);
        const string unitId = "p2-unit-3";
        var unitIndex = Array.FindIndex(room.Package.Units, unit => unit.Id == unitId);
        room.Package.Units[unitIndex] = room.Package.Units[unitIndex] with
        {
            Strain = 5,
            Wounded = new(null, 2, null, null, null, null, null, null, null)
        };
        room.Board.Figures.AddRange([
            Figure("first", 1, 1, "p2", unitId) with { Damage = 6, Strain = 2 },
            Figure("second", 2, 1, "p2", unitId) with { Damage = 6, Strain = 1, Flags = new() { ["wounded"] = true } },
            Figure("third", 3, 1, "p2", unitId) with { Damage = 6, Strain = 3 }
        ]);
        room.Board.Story!.HeroGroups.UnionWith(["first", "second", "third"]);
        var batch = new RuleBatch("recovery-drill");
        var rules = Batch(room, batch);
        rules.Story!.Trigger("delivery", default);
        rules.Drain();
        Assert.Equal(["first", "second", "third"], Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id));

        rules.Resolve("first");
        rules.Drain();
        Assert.Equal(["second", "third"], Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id));

        batch = RoundTrip(batch);
        rules = Batch(room, batch);
        rules.Resolve("second");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal([(0, 3), (0, 5), (3, 6)], room.Board.Figures.Select(figure => (figure.Strain, figure.Damage)));
    }

    [Fact]
    public async Task OnlyLastDefeatFromTheScriptedGroupOffersAnAreaDamageChoice()
    {
        var room = await Create("""
            {
              "id":"burst","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
              "mode":"triggered","timing":["figure.defeated"],
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"source.figure","operator":"eq","value":{"ref":"defeat.figure"}},
                {"type":"compare","ref":"defeat.groupRef","operator":"eq","value":"supply-guard"},
                {"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true}]},
              "operations":[
                {"type":"choose","choiceId":"centre","prompt":"选择爆裂中心","required":true,
                 "source":{"kind":"range","objectKind":"space","anchor":"defeat.origin","range":2}},
                {"type":"roll","dice":["training"],"storeAs":"burst","visibility":"all"},
                {"type":"forEachTarget","target":{"kind":"range","objectKind":"figure","anchor":"choice.centre","range":1},
                 "limit":16,"operations":[{"type":"damage","amount":{"ref":"burst.damage"}}]},
                {"type":"emitStorySignal","id":"burst-resolved","figure":"defeat.figure"}
              ]
            }
            """, events:
            [new("burst-resolved", "爆裂结算完成", null, new("storySignal") { Id = "burst-resolved" },
                null, null, null, null, null, null)]);
        var board = room.Board;
        board.Story!.Groups.Add("supply-guard", "scripted");
        board.Story.Groups.Add("street-guard", "other");
        board.Figures.AddRange([
            Figure("first", 0, 1) with { GroupId = "scripted", Health = 1 },
            Figure("last", 1, 1) with { GroupId = "scripted", Health = 1 },
            Figure("other", 0, 2) with { GroupId = "other", Health = 1 },
            Figure("centre", 3, 1),
            Figure("near", 4, 1, "p2", "p2-unit-1"),
            Figure("far", 5, 1, "p2", "p2-unit-1")
        ]);
        var hooks = new RuleHooks();
        StoryBatch.Register(hooks);
        var batch = new RuleBatch("defeat");
        var rules = new RuleBatchContext(room, board, "p2", new StoryEngine(room, board, room.Seq), hooks, batch);

        FigureDamage.ApplyDamage(rules, "first", 1);
        rules.Drain();
        FigureDamage.ApplyDamage(rules, "other", 1);
        rules.Drain();
        Assert.False(rules.IsPaused);
        Assert.Empty(board.Rolls);

        FigureDamage.ApplyDamage(rules, "last", 1);
        rules.Drain();

        Assert.True(rules.IsPaused);
        Assert.Equal("p1", batch.Choice!.Seat);
        Assert.Contains("cell:3:1", batch.Choice.Options!.Select(option => option.Id));
        Assert.DoesNotContain("cell:4:1", batch.Choice.Options.Select(option => option.Id));
        Assert.Empty(board.Rolls);
        Assert.Empty(board.Story.Events);

        rules.Resolve("cell:3:1");
        rules.Drain();

        Assert.False(rules.IsPaused);
        Assert.Single(board.Rolls);
        Assert.Equal([2, 2, 0], board.Figures.Skip(3).Select(figure => figure.Damage));
        Assert.Contains(board.Story.Events, entry => entry.Id == "burst-resolved");
    }

    [Fact]
    public async Task RoundEndAttachmentCanExhaustForTaskAndPlaceAnAreaEffect()
    {
        var room = await Create("""
            {
              "id":"clear-path","schemaVersion":1,"source":{"kind":"card","ref":"p1-card-01"},
              "mode":"triggered","timing":["round.end"],"cost":{"exhaustForTask":true,"optional":true},
              "conditions":{"type":"hasTargets","target":{"kind":"playerChoice","sameGroupAs":"source.attachedGroup"}},
              "operations":[
                {"type":"choose","choiceId":"anchor","prompt":"选择附属组的棋子","required":true,
                 "source":{"kind":"playerChoice","sameGroupAs":"source.attachedGroup"}},
                {"type":"choose","choiceId":"centre","prompt":"选择落点","required":true,
                 "source":{"kind":"range","objectKind":"space","anchor":"choice.anchor","range":3}},
                {"type":"placeToken","tokenDefId":"practice-rubble",
                 "destination":{"kind":"context","selector":"choice.centre","objectKind":"space"}},
                {"type":"forEachTarget","target":{"kind":"range","objectKind":"figure","anchor":"choice.centre","range":1},
                 "limit":16,"operations":[{"type":"damage","amount":1},{"type":"strain","amount":1}]}
              ]
            }
            """, tokenDefs: [new("practice-rubble", "瓦砾", null, null)]);
        var board = room.Board;
        var zone = board.Zones.Single(item => item.Id == "p1-play");
        var card = new CardView("route-plan", "p1-card-01", true, true) { AttachedToGroupId = "patrol" };
        zone.Cards.Add(card);
        board.Groups.Add(new("patrol", "p1", "p1-unit-1", "巡逻组", false, ["west", "east"]));
        board.Figures.AddRange([
            Figure("west", 1, 1) with { GroupId = "patrol" },
            Figure("east", 3, 1) with { GroupId = "patrol" },
            Figure("centre", 5, 1, "p2", "p2-unit-1"),
            Figure("near", 4, 1),
            Figure("far", 0, 1)
        ]);

        var (decline, declineRules) = EndRound("decline");
        Assert.Equal(["pay", "@skip"], ChoiceIds(decline));
        declineRules.Resolve("@skip");
        declineRules.Drain();
        Assert.Empty(board.Interaction.ExhaustedCardIds);
        Assert.Empty(board.Tokens);

        var (batch, rules) = EndRound("use");
        rules.Resolve("pay");
        rules.Drain();
        Assert.Equal(["east", "west"], ChoiceIds(batch).Order());
        Assert.Contains(card.Id, board.Interaction.ExhaustedCardIds);
        rules.Resolve("east");
        rules.Drain();
        Assert.Contains("cell:5:1", ChoiceIds(batch));

        batch = RoundTrip(batch);
        rules = Batch(room, batch);
        rules.Resolve("cell:5:1");
        rules.Drain();
        Assert.Null(batch.Choice);
        var rubble = Assert.Single(board.Tokens);
        Assert.Equal(("practice-rubble", 5, 1), (rubble.DefId, rubble.X, rubble.Y));
        Assert.Equal([0, 0, 2, 2, 0], board.Figures.Select(figure => figure.Damage));

        Assert.Null(EndRound("already-used").Batch.Choice);
        var nextTask = CampaignCards.EndTask(board);
        Assert.Empty(nextTask.Interaction.ExhaustedCardIds);
        Assert.False(Assert.Single(nextTask.Zones.Single(item => item.Id == zone.Id).Cards).Exhausted);

        (RuleBatch Batch, RuleBatchContext Rules) EndRound(string id)
        {
            var pending = new RuleBatch(id);
            var context = Batch(room, pending);
            EffectRuntime.Enqueue(context, RuleTiming.RoundEnd, id, new(Seat: "p1"));
            context.Drain();
            return (pending, context);
        }

        static IEnumerable<string> ChoiceIds(RuleBatch pending) =>
            Assert.IsType<PendingChoice>(pending.Choice).Options.Select(option => option.Id);
    }

    [Theory]
    [InlineData(1, 64)]
    [InlineData(4, 256)]
    public async Task AutomaticHookLimitsSurviveSaveAndResume(int effects, int limit)
    {
        var room = await Create(AttackFollowUpEffect);
        var hooks = new RuleHooks();
        for (var i = 0; i < effects; ++i)
            hooks.Register(RuleTiming.RoundStatus, RuleHookScope.Mission, i, $"check-{i}", (_, _) => { });
        hooks.Register(RuleTiming.AfterAction, RuleHookScope.Mission, 0, "extra", (_, _) => { });
        RuleBatchContext Begin(RuleBatch b) => new(room, room.Board, "p1", null, hooks, b);
        var batch = new RuleBatch("chain");
        var rules = Begin(batch);
        for (var i = 0; i < 64; ++i)
            rules.Enqueue(RuleTiming.RoundStatus, $"step-{i}");
        Assert.Equal(limit, batch.Scheduled.Count);

        batch = RoundTrip(batch);
        rules = Begin(batch);
        // 整段上限用另一个时点验证，避免同时撞到单项上限。
        var timing = effects == 1 ? RuleTiming.RoundStatus : RuleTiming.AfterAction;
        var error = Assert.Throws<OperationError>(() => rules.Enqueue(timing, "more"));
        Assert.Equal("规则效果触发次数超过上限", error.Message);

        var legacy = RoundTrip(batch with { HookCountStart = null });
        var restored = Begin(legacy);
        Assert.False(restored.Enqueue(RuleTiming.RoundStatus, "step-0"));
        Assert.True(restored.Enqueue(timing, "more"));
        Assert.Equal(limit + 1, legacy.Scheduled.Count);
    }

    private static T RoundTrip<T>(T item) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(item, Database.Json), Database.Json)!;

    private static FigureView Figure(string id, int x, int y, string seat = "p1", string unitDefId = "p1-unit-1") =>
        new(id, id, seat, unitDefId, "演习步兵", x, y, 1, 1, 0, 0, [], [], false) { Health = 10 };

    private static RuleBatchContext Batch(RoomState room, RuleBatch batch) =>
        new(room, room.Board, "p1", new StoryEngine(room, room.Board, room.Seq), new RuleHooks(), batch);

    private static async Task<RoomState> Create(string json, bool door = false, StoryRegion[]? regions = null,
        StoryEventDef[]? events = null, TokenDef[]? tokenDefs = null, EdgeDef[]? edges = null, StoryDoor[]? doors = null,
        int trainingSuccesses = 1)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var unit = demo.Units.Single(item => item.Id == "p1-unit-1") with
        {
            Name = "演习步兵", Attributes = new() { ["training"] = ["training"] }
        };
        var map = new MapDef("spatial-effect-yard", "练习场", 7, 3, Enumerable.Repeat(".......", 3).ToArray(),
            edges ?? (door ? [new("v:2,1", "door", false)] : []), null);
        var script = new MissionScript(new("物资演习", null), [], regions, doors, null,
            [new("delivery", "送达物资", null, new("manual"), null, "manual", "p2", null, null, null), .. events ?? []], [], null);
        var scenario = new ScenarioDef("supplies", "物资演习", map.Id, [], [], null) { Script = script };
        var effect = JsonSerializer.Deserialize<EffectDef>(json, Database.Json)!;
        var training = new DieDef("training", "训练骰", "#008844", "attack", [new(2, trainingSuccesses, 0, 0, 0, 0, null)]);
        var package = demo with
        {
            Dice = [.. demo.Dice, training],
            Units = demo.Units.Select(item => item.Id == unit.Id ? unit : item).ToArray(),
            Maps = [.. demo.Maps, map], Scenarios = [scenario], Effects = [effect],
            Tokens = [.. demo.Tokens, .. tokenDefs ?? []]
        };
        EffectValidation.Validate(package, package.Dice.ToDictionary(die => die.Id));
        var board = new BoardState(map, 1, "p1") { Story = new("book", "mission", 1) };
        return new("room", "code", "练习场", "campaign", package, scenario.Id, DateTimeOffset.UtcNow, [], board);
    }
}

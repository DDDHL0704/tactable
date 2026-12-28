using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class CommandPlayTests
{
    [Theory]
    [InlineData("round.start", null, "轮初才能用")]
    [InlineData("round.status", null, "状态阶段开始时才能用")]
    [InlineData("round.end", null, "轮末才能用")]
    [InlineData("attack.declare", "attacker", "攻击时才能用")]
    [InlineData("attack.declare", "defender", "防守时才能用")]
    [InlineData("attack.declare", "both", "攻击或防守时才能用")]
    [InlineData("activation.end", "support", "激活结束时才能用")]
    [InlineData("figure.beforeDisplacement", "mover", "移动结束、压到别的棋子时才能用")]
    [InlineData("effect.after", "effectUser", "牌面写的能力结算后才能用")]
    [InlineData("effect.after", "exchange", "牌面写的能力结算后才能用")]
    public async Task ResponseReasonMatchesPreviewAndSubmission(string timing, string? role, string reason)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var card = new CardDef("signal", "信号", "command", 0, null, null, null)
        {
            CommandWindow = role is null ? timing : null,
            CommandUser = role is null ? null : new(null, null, null) { AnyFigure = role != "mover", Massive = role == "mover" }
        };
        string[] roles = role switch { null => [], "both" => ["attacker", "defender"], _ => [role] };
        var operation = role == "exchange" ? """{"type":"returnExchangePayment"}"""
            : """{"type":"draw","deck":"source.deck","count":1,"visibility":"owner"}""";
        var effects = roles.Select(response => JsonSerializer.Deserialize<EffectDef>($$"""
            {"id":"signal-{{response}}","schemaVersion":1,"source":{"kind":"card","ref":"signal","commandResponse":"{{response}}"},
             "mode":"triggered","timing":["{{timing}}"],"operations":[{{operation}}]}
            """, Database.Json)!).ToArray();
        await game.Join(demo with { Cards = [.. demo.Cards, card], Effects = effects });
        await game.Group("p1", 3);
        await game.Group("p2", 3);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        var view = await game.Red.Apply(new { type = "card.add", defId = card.Id, zoneId = "p1-hand" }, game.Token);
        var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == card.Id).Id;
        var option = Assert.Single((await game.Red.Commands(game.Token)).Cards, c => c.CardId == cardId);
        var result = await game.Red.Do(new { type = "card.playCommands", plays = new[] { new { cardId } },
            seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.False(result.Ok);
        Assert.False(option.Playable);
        Assert.Equal(reason, option.Reason);
        Assert.Equal(reason, result.Error);
    }

    [Fact]
    public async Task CommandPreviewIsPrivateAndDoesNotPublishAView()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var package = demo with
        {
            Id = "private-hand",
            Cards = demo.Cards.Select(c => c.Id is "p1-card-01" or "p1-card-02" ? c with { Deck = "command" } : c).ToArray()
        };
        using var result = await http.PutAsJsonAsync("/api/packages/private-hand", package, token);
        result.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await using var observer = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        await observer.Connect(room, "旁观", token);
        var before = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var other = await blue.View(v => v.Seq == before.Seq, token);
        var watching = await observer.View(v => v.Seq == before.Seq, token);
        var cardId = Assert.Single((await red.Commands(token)).Cards).CardId;
        Assert.Empty((await blue.Commands(token)).Cards);
        Assert.False((await blue.Commands(token, new { cardId })).CanSubmit);
        await Assert.ThrowsAsync<HubException>(() => observer.Commands(token));

        // 固定同一份房间快照，只换暗牌。两种非持牌视角的完整推送内容都应相同。
        var state = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive());
        var hand = state.Board.Zones.Single(z => z.Id == "p1-hand");
        var players = new[] { Guid.Parse(blue.PlayerId), Guid.Parse(observer.PlayerId) };
        string[] PublicViews() => players.Select(p => JsonSerializer.Serialize(state.View(p, []), Database.Json)).ToArray();
        var original = PublicViews();
        hand.Cards[0] = hand.Cards[0] with { DefId = "p1-card-02" };
        Assert.Equal(original, PublicViews());

        var next = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId } } }, token);
        Assert.Equal(before.ViewOrder + 1, next.ViewOrder);
        Assert.Equal(other.ViewOrder + 1, (await blue.View(v => v.Seq == next.Seq, token)).ViewOrder);
        Assert.Equal(watching.ViewOrder + 1, (await observer.View(v => v.Seq == next.Seq, token)).ViewOrder);
        Assert.Empty((await red.Commands(token)).Cards);
        await red.Apply(new { type = "undo" }, token);
        Assert.True((await red.Commands(token, new { cardId })).CanSubmit);
    }

    [Theory]
    [InlineData("p1", "红方")]
    [InlineData("p2", "蓝方")]
    public async Task CommandPlaySummaryNamesTheSeatOnce(string seat, string label)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var defId = seat + "-card-01";
        var package = demo with
        {
            Id = "summary",
            Cards = demo.Cards.Select(c => c.Id == defId ? c with { Deck = "command" } : c).ToArray()
        };
        using var result = await http.PutAsJsonAsync("/api/packages/summary", package, token);
        result.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, "skirmish", packageId: package.Id);
        await using var player = new TableSession(app);
        await player.Join(room, "玩家", seat, token);
        var zoneId = seat + "-hand";
        var hand = await player.Apply(new { type = "card.add", defId, zoneId }, token);
        var cardId = hand.Zones.Single(z => z.Id == zoneId).Cards.Single().Id;
        var view = await player.Apply(new { type = "card.playCommands", plays = new[] { new { cardId } } }, token);
        var summary = Assert.Single(view.Log, line => line.Text.Contains("打出 1 张指令牌"));
        Assert.Equal($"{label} 打出 1 张指令牌", summary.Text);
        Assert.Equal(seat, summary.Seat);
    }

    // 要选相邻敌人的牌，旁边没有敌人时不能打，牌留在手里，也不公开。
    [Theory]
    [InlineData("condition", false)]
    [InlineData("condition", true)]
    [InlineData("attack", false)]
    [InlineData("attack", true)]
    public async Task CommandWithoutAUsableEffectStaysInHand(string kind, bool adjacent)
    {
        await using var game = new SkirmishOpeningTests.Game();
        var demo = await game.Demo();
        var effect = JsonSerializer.Deserialize<EffectDef>(kind == "condition" ? """
            {"id":"strike","schemaVersion":1,"source":{"kind":"card","ref":"strike"},"mode":"triggered","timing":["card.commandPlay"],
              "conditions":{"type":"all","all":[
                {"type":"compare","ref":"card.id","operator":"eq","value":{"ref":"source.card"}},
                {"type":"hasTargets","target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"}}]},
              "operations":[{"type":"damage","amount":1,"target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"}}]}
            """ : """
            {"id":"strike","schemaVersion":1,"source":{"kind":"card","ref":"strike"},"mode":"triggered","timing":["card.commandPlay"],
              "conditions":{"type":"compare","ref":"card.id","operator":"eq","value":{"ref":"source.card"}},
              "operations":[{"type":"extraAttack","attacker":{"kind":"self","objectKind":"figure"},
                "target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"},"requireCandidate":true}]}
            """, Database.Json)!;
        await game.Join(demo with
        {
            Cards = [.. demo.Cards, new("strike", "突击", "command", 0, null, null, null) { CommandUser = new(null, null, null) { AnyFigure = true } }],
            Effects = [effect]
        });
        var red = await game.Group("p1", 3);
        var blue = await game.Group("p2", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = red.FigureIds[0], x = 1, y = 1 }, game.Token);
        await game.Blue.Apply(new { type = "figure.move", figureId = blue.FigureIds[0], x = adjacent ? 2 : 9, y = adjacent ? 1 : 8 }, game.Token);
        await game.Red.Apply(new { type = "skirmish.setupComplete" }, game.Token);
        await game.Red.Apply(new { type = "card.add", defId = "strike", zoneId = "p1-hand" }, game.Token);
        var view = await game.Red.Apply(new { type = "activation.start", groupId = red.Id }, game.Token);
        var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == "strike").Id;
        var preview = await game.Red.Invoke<JsonElement>("QueryCommandPlays", [Array.Empty<object>()], game.Token);
        Assert.Equal(view.ViewOrder, preview.GetProperty("viewOrder").GetInt64());
        var option = preview.GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("cardId").GetString() == cardId);
        Assert.Equal(adjacent, option.GetProperty("playable").GetBoolean());
        Assert.Equal(adjacent, option.GetProperty("figureIds").EnumerateArray().Any(id => id.GetString() == red.FigureIds[0]));
        Assert.False(option.TryGetProperty("queueOnlyFigureIds", out _));
        var result = await game.Red.Do(new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = red.FigureIds[0] } }, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, game.Token);
        Assert.Equal(adjacent, result.Ok);
        if (adjacent && kind == "attack")
        {
            game.Red.ConfirmAttacks = false;
            var pending = await game.Red.View(v => v.Seq == result.Seq, game.Token);
            Assert.Equal("attack.confirm", pending.Action.Choice?.Kind);
            Assert.Equal(view.Action.ActionsLeft, pending.Action.ActionsLeft);
            Assert.Empty(pending.Rolls);
            var waiting = await game.Blue.View(v => v.Seq == result.Seq, game.Token);
            Assert.Equal(blue.FigureIds[0], waiting.Action.Choice?.Attack?.Target?.Id);
            Assert.Null(waiting.Action.Choice?.Options);
        }
        if (adjacent)
            return;
        Assert.Equal("现在没有合法目标，或不满足这张牌的使用条件", result.Error);
        Assert.Equal(result.Error, option.GetProperty("reason").GetString());
        var blueView = await game.Restart();
        Assert.DoesNotContain(blueView.Zones.SelectMany(z => z.Cards), c => c.DefId == "strike");
        var restored = Assert.Single((await game.Red.Commands(game.Token)).Cards, c => c.CardId == cardId);
        Assert.False(restored.Playable);
        Assert.Equal(result.Error, restored.Reason);
    }

    [Theory]
    [InlineData(0, "skip", 1)]
    [InlineData(0, "cancel", 0)]
    [InlineData(0, "counter", 1)]
    [InlineData(0, "move", 0)]
    [InlineData(1, "over", 1)]
    public async Task CancellationPrecedesEffectsAndCanItselfBeCancelled(int cost, string mode, int score)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var award = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""", Database.Json)!;
        var package = demo with
        {
            Id = "cancel-test",
            Units = demo.Units.Select(u => u.Id == "p1-unit-3" ? u with { Tags = ["guard"] } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id switch
            {
                "p1-card-01" => c with { Cost = cost },
                "p2-card-01" => c with { Cost = 1, CommandCancel = new(true, 0, null) },
                "p1-card-02" => c with { Cost = 2, CommandCancel = new(true, null, "guard") },
                _ => c
            }).ToArray(),
            Effects = [new("award", 1, new("card", "p1-card-01"), "triggered", [RuleTiming.CommandCardPlay], [award])
            {
                Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
            }]
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/cancel-test", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        if (mode == "counter")
        {
            var group = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = "p1-unit-3" }, token);
            await red.Apply(new { type = "figure.move", figureId = group.Groups[^1].FigureIds[0], x = 1, y = 1 }, token);
            await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, token);
        }
        var hand = await blue.Apply(new { type = "card.add", defId = "p2-card-01", zoneId = "p2-hand" }, token);
        var cancel = Assert.Single(hand.Zones.Single(z => z.Id == "p2-hand").Cards).Id;
        var first = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var cardId = first.Zones.Single(z => z.Id == "p1-hand").Cards[^1].Id;
        var view = mode == "move"
            ? await red.Apply(new { type = "card.move", cardId, toZoneId = "p1-play", faceUp = true }, token)
            : await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId } } }, token);
        if (mode != "over")
        {
            Assert.Null(view.Action.Choice!.Options);
            Assert.Equal(0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
            var response = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options != null, token);
            view = await Resolve(blue, response, mode == "skip" ? "@skip" : cancel);
            if (mode == "counter")
            {
                var next = await red.View(v => v.Action.Choice?.Options != null, token);
                view = await Resolve(red, next, next.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(score, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.All(view.Zones.Where(z => z.Kind == "play"), z => Assert.Empty(z.Cards));
        Assert.Equal(mode == "counter" ? 2 : 1, view.Zones.Single(z => z.Id == "p1-discard").Cards.Length);
        Assert.Equal(mode is "skip" or "over" ? 0 : 1, view.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(first.Zones.Single(z => z.Id == "p1-hand").Cards, undo.Zones.Single(z => z.Id == "p1-hand").Cards);

        Task<TableView> Resolve(TableSession player, TableView pending, string optionId) =>
            player.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice!.Id, optionId,
                seq = pending.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
    }

    [Theory]
    [InlineData("p1", 3, 7, 4)]
    [InlineData("p2", 7, 3, 4)]
    [InlineData("p1", 4, 7, 4)]
    [InlineData("p2", 3, 7, 7)]
    public async Task CommandScoreLeadIsRelativeToPlayerAndUpdatedBetweenCards(
        string seat, int redScore, int blueScore, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var tracker = $"vp-{seat}";
        var award = JsonSerializer.Deserialize<EffectOp>($$"""
            {"type":"resource","target":"{{seat}}","resourceId":"{{tracker}}","delta":1}
            """, Database.Json)!;
        var effects = new[] { "01", "02" }.Select(id =>
            new EffectDef($"award-{id}", 1, new("card", $"{seat}-card-{id}"), "triggered",
                [RuleTiming.CommandCardPlay], [award])
            {
                Conditions = new("compare") { Ref = "card.opponentScoreLead", Operator = "gte",
                    Value = JsonSerializer.SerializeToElement(4) }
            }).ToArray();
        var package = demo with { Id = "score-test", Effects = effects };
        using var imported = await http.PutAsJsonAsync("/api/packages/score-test", package, token);
        imported.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        await red.Apply(new { type = "tracker.set", trackerId = "vp-p1", value = redScore }, token);
        await blue.Apply(new { type = "tracker.set", trackerId = "vp-p2", value = blueScore }, token);
        var player = seat == "p1" ? red : blue;
        var zoneId = $"{seat}-hand";
        await player.Apply(new { type = "card.add", defId = $"{seat}-card-01", zoneId }, token);
        var hand = await player.Apply(new { type = "card.add", defId = $"{seat}-card-02", zoneId }, token);
        var plays = hand.Zones.Single(z => z.Id == zoneId).Cards.Select(c => new { cardId = c.Id }).ToArray();
        if (expected == (seat == "p1" ? redScore : blueScore))
        {
            var refused = await player.Do(new { type = "card.playCommands", plays, seq = hand.Seq, requestId = "no-lead" }, token);
            Assert.Equal("现在没有合法目标，或不满足这张牌的使用条件", refused.Error);
            return;
        }
        var done = await player.Apply(new { type = "card.playCommands", plays }, token);
        Assert.Equal(expected, done.Trackers.Single(t => t.Id == tracker).Value);
        var undo = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(seat == "p1" ? redScore : blueScore, undo.Trackers.Single(t => t.Id == tracker).Value);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == zoneId).Cards.Length);
    }

    [Fact]
    public async Task CommandsRequireOneEligibleFigureStayPublicUntilResolvedThenDiscardAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var unit = demo.Units.Single(u => u.Id == "p1-unit-3");
        static EffectOp Op(string json) => JsonSerializer.Deserialize<EffectOp>(json, Database.Json)!;
        var package = demo with
        {
            Id = "command-test",
            Units = demo.Units.Select(u => u.Id switch
            {
                "p1-unit-3" => u with { Unique = true, Faction = "station", Tags = ["heavy", "guard"] },
                "p1-unit-4" => u with { Faction = "station", Tags = ["guard"] },
                _ => u
            }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == "p1-card-01" ? c with
            {
                CommandUser = new(unit.Name, "station", ["heavy", "guard"]) { Unique = true }
            } : c).ToArray(),
            Effects = [new("inspect", 1, new("card", "p1-card-01"), "triggered", [RuleTiming.CommandCardPlay],
                [Op("""
                    {"type":"choose","choiceId":"mode","prompt":"选择执行方式","required":true,
                     "source":[{"id":"send","label":"发出信号"},{"id":"keep","label":"维持信号"}]}
                    """),
                 Op("""{"type":"damage","target":{"kind":"self"},"amount":{"sum":[{"ref":"board.round"},{"ref":"source.discardCopies"}]}}""")]),
                new("discard-point", 1, new("unit", unit.Id), "triggered", [RuleTiming.CardDiscard],
                    [Op("""{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")])]
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/command-test", package, token);
        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红队", "p1", token);
        await blue.Join(room, "蓝队", "p2", token);
        var actor = await Place(3, 1);
        var other = await Place(4, 3);
        await red.Apply(new { type = "card.add", defId = "p1-card-01", count = 2, zoneId = "p1-hand" }, token);
        var hand = await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, token);
        var cards = Cards(hand, "hand").ToArray();
        var first = new { cardId = cards[0].Id, figureId = actor };
        var same = new { cardId = cards[1].Id, figureId = actor };
        var second = new { cardId = cards[2].Id };
        const string type = "card.playCommands";
        var hidden = await blue.Do(new { type, plays = new[] { first } }, token);
        Assert.False(hidden.Ok);
        Assert.Contains("本方手中", hidden.Error);
        foreach (var id in new[] { null, other })
        {
            var wrong = await red.Do(new { type, plays = new[] { new { cardId = cards[0].Id, figureId = id } } }, token);
            Assert.Contains("同时符合", wrong.Error);
        }
        var move = await red.Do(new { type = "card.move", cardId = first.cardId, toZoneId = "p1-play" }, token);
        Assert.Contains("指定使用棋子", move.Error);
        var duplicate = await red.Do(new { type, plays = new[] { first, same } }, token);
        Assert.Contains("同名", duplicate.Error);
        var waiting = await red.Apply(new { type, plays = new object[] { first, second } }, token);
        var choice = Assert.IsType<ChoiceView>(waiting.Action.Choice);
        Assert.Empty(Cards(waiting, "discard"));
        Assert.Equal(first.cardId, Assert.Single(Cards(waiting, "play")).Id);
        var publicView = await blue.View(v => v.Seq == waiting.Seq, token);
        Assert.Equal("p1-card-01", Assert.Single(Cards(publicView, "play")).DefId);
        Assert.All(Cards(publicView, "hand"), card => Assert.Null(card.DefId));
        Assert.Null(publicView.Action.Choice!.Options);
        var done = await red.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "send",
            seq = waiting.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        Assert.Null(done.Action.Choice);
        Assert.Empty(Cards(done, "play"));
        Assert.Equal(new[] { first.cardId, second.cardId }, Cards(done, "discard").Select(card => card.Id));
        Assert.All(Cards(done, "discard"), card => Assert.True(card.FaceUp));
        Assert.Equal(1, done.Figures.Single(f => f.Id == actor).Damage);
        Assert.Equal(2, done.Trackers.Single(t => t.Id == "vp-p1").Value);
        var later = await red.Apply(new { type, plays = new[] { same } }, token);
        var again = await red.Apply(new { type = "choice.resolve", choiceId = later.Action.Choice!.Id, optionId = "send",
            seq = later.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        Assert.Equal(3, again.Figures.Single(f => f.Id == actor).Damage);
        await red.Apply(new { type = "undo" }, token);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cards.Select(card => card.Id), Cards(undo, "hand").Select(card => card.Id));
        Assert.Empty(Cards(undo, "discard"));
        Assert.Equal(0, undo.Figures.Single(f => f.Id == actor).Damage);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);

        async Task<string> Place(int number, int x)
        {
            var view = await red.Apply(new { type = "group.create", owner = "p1", unitDefId = $"p1-unit-{number}" }, token);
            var figureId = view.Groups[^1].FigureIds[0];
            await red.Apply(new { type = "figure.move", figureId, x, y = 1 }, token);
            return figureId;
        }
        static IEnumerable<CardView> Cards(TableView view, string kind) => view.Zones.Single(z => z.Id == $"p1-{kind}").Cards;
    }

    [Theory]
    [InlineData("unique")]
    [InlineData("unit")]
    [InlineData("faction")]
    [InlineData("tag")]
    [InlineData("massive")]
    [InlineData("large")]
    [InlineData("wide")]
    [InlineData("conflict")]
    [InlineData("neither")]
    [InlineData("second")]
    [InlineData("any")]
    [InlineData("missing")]
    [InlineData("empty")]
    public async Task EachPrintedRestrictionAppliesToTheChosenUser(string mismatch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var unit = demo.Units.Single(u => u.Id == "p1-unit-3");
        var restrictions = new CommandUserDef(mismatch == "unit" ? "巡线员" : unit.Name,
            mismatch == "faction" ? "field" : "station", ["guard", mismatch == "tag" ? "light" : "heavy"])
        {
            TagsAny = mismatch == "neither" ? ["light", "fast"] : ["fast", "heavy"],
            Small = mismatch is "second" or "conflict",
            Large = mismatch is "large" or "wide" or "conflict",
            Unique = mismatch == "unique",
            Massive = mismatch == "massive"
        };
        if (mismatch is "any" or "missing")
            restrictions = new(null, null, null) { AnyFigure = true };
        if (mismatch == "empty")
            restrictions = new(null, null, null) { TagsAny = [] };
        var package = demo with
        {
            Id = "command-user",
            Units = demo.Units.Select(u => u == unit ? u with { Faction = "station", Tags = ["guard", "heavy"],
                Size = mismatch == "wide" ? new(2, 1) : u.Size } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == "p1-card-01" ? c with { CommandUser = restrictions } : c).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/command-user", package, token);
        if (mismatch is "empty" or "conflict")
        {
            Assert.False(imported.IsSuccessStatusCode);
            Assert.Contains("指令牌使用条件无效", await imported.Content.ReadAsStringAsync(token));
            return;
        }
        imported.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var player = new TableSession(app);
        await player.Join(room, "守卫", "p1", token);
        var created = await player.Apply(new { type = "group.create", owner = "p1", unitDefId = unit.Id }, token);
        var figureId = Assert.Single(created.Figures).Id;
        await player.Apply(new { type = "figure.move", figureId, x = 1, y = 1 }, token);
        var hand = await player.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var cardId = Assert.Single(hand.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        var result = await player.Do(new { type = "card.playCommands", plays = new[] { new { cardId, figureId = mismatch == "missing" ? null : figureId } } }, token);
        if (mismatch is "second" or "any" or "wide")
        {
            Assert.True(result.Ok, result.Error);
            var restored = await player.Apply(new { type = "undo" }, token);
            Assert.Equal(cardId, Assert.Single(restored.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
            return;
        }
        Assert.False(result.Ok);
        Assert.Contains("同时符合", result.Error);
    }
}

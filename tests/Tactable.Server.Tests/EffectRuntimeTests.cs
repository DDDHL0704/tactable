using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class EffectRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptionalMovementResponseExplainsTriggerAndBenefit(bool explicitHint)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("watch-step", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"extraMovement","target":{"kind":"self"},"points":3,"immediateOutsideActivation":true}""")
            with { NameZh = "巡道侧步", Hint = explicitHint ? new("获得 3 个移动点。") : null,
                Cost = new() { Damage = 1, Optional = true } };
        var room = await Create(http, token, [effect], demo => demo with
        {
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var mover = await Place(red, "p1", 1, 1, token);
        var owner = await Place(blue, "p2", 2, 2, token);
        await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var step = await red.Apply(new { type = "figure.move", figureId = mover.FigureIds[0], x = 2, y = 1 }, token);
        var prompt = await blue.View(v => v.Seq == step.Seq, token);
        Assert.StartsWith($"{mover.Label}刚走了1格，距{owner.Label}有1格。", prompt.Action.Choice!.Prompt);
        if (!explicitHint)
            Assert.Contains($"要不要使用「{owner.Label}」的「巡道侧步」", prompt.Action.Choice.Prompt);
        Assert.Contains(explicitHint ? "3 个移动点" : "得3移动点", prompt.Action.Choice.Prompt);
        Assert.Equal(2, prompt.Action.Choice.Prompt.Split("移动点").Length);
    }

    [Fact]
    public async Task ActivationButtonsUseNamesAndDisambiguateOnlyAvailableActions()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var signal = Effect("signal", "unit", Unit, RuleTiming.EffectActivate, """{"type":"score","points":1}""") with
        {
            Mode = "activated", NameZh = "校准信号盘", Hint = new("Tune", "花 1 个行动校准信号盘。"),
            TextZh = "校准后得 1 分。", Cost = new("action", 1)
        };
        var card = signal with
        {
            Id = "dial", Source = new("card", "dial-card"), NameZh = null, Cost = null,
            Hint = new("Turn", "转动刻度盘得 1 分。"), TextZh = "操作：转动刻度盘。"
        };
        var left = card with { Id = "left", NameZh = "调节刻度", Hint = null, TextZh = "向左调一格。" };
        var right = left with { Id = "right", Hint = new("Turn right", "向右调一格。"), TextZh = "顺时针转动。" };
        var task = signal with
        {
            Id = "station", Source = new("scenario", "supplies") { ActivationActor = true },
            Hint = new("Check", "花 1 个行动检查台站。")
        };
        var room = TestRoom(package with
        {
            Cards = [.. package.Cards, new("dial-card", "Dial", "tool", null, null, null, null) { NameZh = "演习刻度盘" }],
            Effects = [signal, signal with { Id = "other", Source = new("unit", Enemy) }, card, left, right, task]
        });
        var board = room.Board;
        board.Figures.Add(NoticeFigure("actor", "group", "p1", Unit, 1, 1));
        board.Groups.Add(new("group", "p1", Unit, "演习组", false, ["actor"]));
        board.Activation = new("group", "p1", "actor", 2, []);
        board.Zones.Add(new("tools", "p1", "play", "场上", "all", [new("dial", "dial-card", true, false)]));
        var options = EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)).ToDictionary(o => o.Label);

        Assert.Equal("花 1 个行动校准信号盘。", options["校准信号盘"].Description);
        Assert.Equal("1 个行动", options["校准信号盘"].Cost);
        Assert.Equal("转动刻度盘得 1 分。", options["演习刻度盘"].Description);
        Assert.Equal("dial", options["演习刻度盘"].CardId);
        Assert.Contains("向左调一格。", options.Keys);
        Assert.Contains("向右调一格。", options.Keys);
        Assert.Null(options["花 1 个行动检查台站。"].Cost);
        Assert.Equal(task.TextZh, options["花 1 个行动检查台站。"].Description);
    }

    [Theory]
    [InlineData(2, 2, 0, 2)]
    [InlineData(8, 4, 3, 5)]
    [InlineData(8, 4, 4, 4)]
    public async Task MarkerSupplyIsSharedAcrossFigures(int limit, int carried, int other, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var gain = Effect("gain", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"charge","delta":1,"supplyLimit":LIMIT,"target":{"kind":"self"}}"""
                .Replace("LIMIT", limit.ToString()));
        var room = TestRoom(package with { Effects = [gain] });
        PackageValidation.Validate(room.Package);
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1) with { Markers = [new("charge", "充能", carried)] };
        room.Board.Figures.Add(actor);
        if (other > 0)
            room.Board.Figures.Add(NoticeFigure("other", "other-group", "p2", Enemy, 2, 1)
                with { Markers = [new("charge", "充能", other)] });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("supply"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "supply", new("p1", actor.Id));
        rules.Drain();
        Assert.Equal(expected, InstanceMarkers.Count(room.Board.Figures[0].Markers, "charge"));
    }

    [Theory]
    [InlineData("tool", false)]
    [InlineData("crate", false)]
    [InlineData("@skip", false)]
    [InlineData("tool", true)]
    [InlineData("@supply", true)]
    public async Task SupplyAllowsMovingOneMarkerEvenWhenAnotherIsAvailable(string choice, bool available)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var gain = Effect("gain", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"charge","delta":1,"supplyLimit":2,"moveExisting":true,"target":{"kind":"self"}}""");
        var room = TestRoom(package with { Effects = [gain] });
        PackageValidation.Validate(room.Package);
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        var play = room.Board.Zones.Single(zone => zone.Id == "p1-play");
        play.Cards.Add(new("tool", "p1-card-01", true, false) { Markers = [new("charge", "充能", 1)] });
        if (!available)
            room.Board.Tokens.Add(new("crate", null, "箱子", null, 2, 1, true, null) { Markers = [new("charge", "充能", 1)] });
        var batch = new RuleBatch("supply");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "supply", new("p1", actor.Id));
        rules.Drain();
        string[] expected = available ? ["@supply", "tool"] : ["crate", "tool", "@skip"];
        Assert.Equal(expected, batch.Choice!.Options!.Select(item => item.Id));
        Assert.Equal(1, InstanceMarkers.Count(play.Cards[0].Markers, "charge"));
        Assert.Null(room.Board.Figures[0].Markers);
        rules.Resolve(choice);
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(choice == "@skip" ? 0 : 1, InstanceMarkers.Count(room.Board.Figures[0].Markers, "charge"));
        if (!available)
            Assert.Equal(choice == "crate" ? 0 : 1, InstanceMarkers.Count(room.Board.Tokens[0].Markers, "charge"));
        Assert.Equal(choice == "tool" ? 0 : 1, InstanceMarkers.Count(play.Cards[0].Markers, "charge"));
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 1)]
    [InlineData(null, false, 1)]
    public async Task NearbyAllyUsesUnitUniqueness(bool? filter, bool unique, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var bonus = Effect("support", "unit", Enemy, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"charge","delta":1,"target":{"kind":"self"}}""") with
        {
            Conditions = new("hasTargets")
            {
                Target = new("range") { Range = 3, Relation = "ally", ObjectKind = "figure", UnitUnique = filter }
            }
        };
        package = package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Unique = unique, Figures = 1 } : unit).ToArray(),
            Effects = [bonus]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var holder = NoticeFigure("holder", "holder-group", "p2", Enemy, 1, 1);
        room.Board.Figures.Add(holder);
        room.Board.Figures.Add(NoticeFigure("ally", "ally-group", "p2", Unit, 2, 1));
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new RuleBatch("practice"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "practice", new("p2", holder.Id));
        rules.Drain();
        Assert.Equal(expected, InstanceMarkers.Count(room.Board.Figures.Single(f => f.Id == holder.Id).Markers, "charge"));
    }

    [Theory]
    [InlineData("holder", true, 1)]
    [InlineData("holder", false, 0)]
    [InlineData("other", true, 0)]
    public async Task HeroCardConditionRequiresOwnFaceUpPlayCard(string zoneOwner, bool faceUp, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var bonus = Effect("bonus", "unit", Enemy, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"charge","delta":1,"target":{"kind":"self"}}""") with
        {
            Conditions = new("compare") { Ref = "source.hasHeroCard.p2-card-01", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(true) }
        };
        package = package with { Effects = [bonus] };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var holder = NoticeFigure("holder", "holder-group", "p2", Enemy, 1, 1);
        room.Board.Figures.Add(holder);
        room.Board.Groups.Add(new(holder.GroupId, "p2", Enemy, "支援组", false, [holder.Id]) { HeroId = "holder" });
        room.Board.Zones.Add(new("p2-hero-" + zoneOwner, "p2", "play", "演习牌区", "all",
            [new("support", "p2-card-01", faceUp, false)]));
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new RuleBatch("practice"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "practice", new("p2", holder.Id));
        rules.Drain();
        Assert.Equal(expected, InstanceMarkers.Count(room.Board.Figures.Single().Markers, "charge"));
    }

    [Fact]
    public async Task InterruptedMoveBacktracksToLegalStopWithoutRefundingEnteredSpaces()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var stall = Effect("stall", "scenario", "supplies", RuleTiming.FigureEnterSpace,
            """{"type":"applyCondition","conditionId":"stun","target":{"kind":"context","selector":"activation.figure"}}""") with
        {
            Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("cell:2:1") }
        };
        var room = await Create(http, token, [stall], package => package with
        {
            Conditions = [.. package.Conditions, new("stun", "眩晕", "#8866aa")],
            Maps = package.Maps.Select(map => map with { Edges = [],
                Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 0, 1, token);
        var ally = await Place(red, "p1", 2, 1, token);
        var figureId = actor.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new { type = "figure.move", figureId, x = 3, y = 1,
            path = new[] { new { x = 1, y = 1 }, new { x = 2, y = 1 }, new { x = 3, y = 1 } } }, token);
        Assert.Equal(1, moved.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(2, moved.Figures.Single(f => f.Id == ally.FigureIds[0]).X);
        Assert.Contains("stun", moved.Figures.Single(f => f.Id == figureId).Conditions);
        Assert.Equal(ready.Action.MovementPoints - 2, moved.Action.MovementPoints);

        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, red.PlayerId);
        var read = await restored.Connect(room, "红方", token);
        Assert.Equal(1, read.Figures.Single(f => f.Id == figureId).X);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == figureId).X);
        Assert.DoesNotContain("stun", undone.Figures.Single(f => f.Id == figureId).Conditions);
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);
    }

    [Fact]
    public async Task MassiveMovementStopsIfANewOccupantArrivesBeforeDisplacement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var enter = Effect("enter", "unit", Enemy, RuleTiming.FigureBeforeDisplacement,
            """{"type":"move","target":{"kind":"self"},"destination":{"x":3,"y":1},"points":1}""");
        var room = await Create(http, token, [enter], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit
                ? unit with { Massive = true, Size = new(2, 1) } : unit).ToArray(),
            Maps = package.Maps.Select(map => map with { Edges = [],
                Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var newcomer = (await Place(red, "p2", 3, 2, token)).FigureIds[0];
        var created = await red.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        var occupant = created.Groups[^1].FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId = occupant, x = 4, y = 1 }, token);
        var figureId = actor.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new { type = "figure.move", figureId, x = 3, y = 1 }, token);
        Assert.Null(moved.Action.Choice);
        Assert.Equal(1, moved.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(1, moved.Figures.Single(f => f.Id == newcomer).Y);
        Assert.Equal(4, moved.Figures.Single(f => f.Id == occupant).X);
        Assert.Equal(0, moved.Action.MovementPoints);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(2, undone.Figures.Single(f => f.Id == newcomer).Y);
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivationLimitIncludesEndWindowAndResetsForNextFigure(bool multi)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("once", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"patrol","delta":1,"target":{"kind":"self"}}""") with
        {
            Timing = [RuleTiming.ActivationStart, RuleTiming.ActivationEnd],
            Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) },
            Limits = new(PerActivation: 1)
        };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var groupId = group.Id;
        var figureId = group.FigureIds[0];
        var second = group.FigureIds[1];
        if (multi)
            await red.Apply(new { type = "figure.move", figureId = second, x = 2, y = 1 }, token);
        else
            await red.Apply(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token);
        await red.Apply(new { type = "activation.start", groupId, figureId }, token);
        var ended = await red.Apply(new { type = "activation.end" }, token);
        static int Count(TableView view, string id) =>
            Assert.Single(view.Figures.Single(f => f.Id == id).Markers!, m => m.Id == "patrol").Count;
        Assert.Equal(1, Count(ended, figureId));
        var next = multi
            ? await red.Apply(new { type = "activation.figure", figureId = second }, token)
            : await red.Apply(new { type = "activation.start", groupId, figureId }, token);
        Assert.Equal(multi ? 1 : 2, Count(next, multi ? second : figureId));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task TurnPassPrecedesGroupEffectsAndPreservesActivation(bool opponent, bool pass)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var offer = Effect("wait", "card", "p1-card-01", RuleTiming.ActivationTurn,
            """{"type":"passActivationTurn"}""") with { Cost = new() { Exhaust = true, Optional = true } };
        var before = Effect("prepare", "scenario", "supplies", RuleTiming.ActivationBeforeStart,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var room = await Create(http, token, [before, offer]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        if (opponent)
            await Place(red, "p2", 3, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        var start = new { type = "activation.start", groupId = group.Id };
        var view = await red.Apply(start, token);
        if (opponent)
        {
            Assert.Null(view.Activation);
            Assert.Equal(0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
            view = await red.Apply(Choose(view, pass ? "pay" : "@skip"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(0, view.Groups.Single(g => g.Id == group.Id).ActivationsUsed);
        Assert.Equal(pass ? 0 : 1, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        if (!pass)
        {
            Assert.Equal(group.Id, view.Activation?.GroupId);
            return;
        }
        Assert.Null(view.Activation);
        Assert.Equal("p2", view.ActivationTurn);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal("p1", undone.ActivationTurn);
        Assert.NotNull((await red.Apply(start, token)).Action.Choice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstGroupIncludesLaterMembersButNotAnotherActivation(bool multi)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("bonus", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"extraMovement","points":1,"target":{"kind":"context","selector":"activation.figure"}}""") with
        {
            Conditions = new("compare") { Ref = "activation.firstGroup", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(true) }
        };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var groupId = group.Id;
        var second = group.FigureIds[1];
        if (multi)
            await red.Apply(new { type = "figure.move", figureId = second, x = 2, y = 1 }, token);
        else
            await red.Apply(new { type = "group.setActivationTokens", groupId, tokens = 2 }, token);
        var start = new { type = "activation.start", groupId, figureId = group.FigureIds[0] };
        Assert.Equal(1, (await red.Apply(start, token)).Action.MovementPoints);
        await red.Apply(new { type = "activation.end" }, token);
        var next = multi
            ? await red.Apply(new { type = "activation.figure", figureId = second }, token)
            : await red.Apply(start, token);
        Assert.Equal(multi ? 1 : 0, next.Action.MovementPoints);
    }

    [Theory]
    [InlineData("p1", "attacker", true)]
    [InlineData("p2", "defender", true)]
    [InlineData("p2", "defender", false)]
    [InlineData("p1", "defender", false)]
    [InlineData("p2", "defender", true, true)]
    [InlineData("p1", "attacker", false, true)]
    [InlineData("p1", "attacker", true, false, true)]
    [InlineData("p1", "attacker", true, false, false)]
    public async Task AttackCommandUsesOnlyTheParticipantsHandAndResumesOnce(string seat, string role, bool accept,
        bool after = false, bool? cancel = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var id = $"{seat}-card-01";
        var response = Effect("support", "card", id, after ? RuleTiming.AttackAfter : RuleTiming.AttackRoll,
            after ? """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""" :
            """{"type":"modifyRoll","roll":"current","field":"accuracy","delta":3}""") with
        {
            Source = new("card", id) { CommandResponse = role },
            Conditions = new("all")
            {
                All = [new("compare") { Ref = "attack.attackerActive", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) },
                    new("compare") { Ref = "attack.targetSawAttackerAtActivationStart", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(true) }]
            }
        };
        List<EffectDef> effects = [response,
            Effect("observe", "card", id, RuleTiming.CommandCardPlay,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")];
        if (!after)
            effects.Add(Effect("later", "card", id, RuleTiming.AttackAfter,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""") with
            {
                Source = new("card", id) { CommandFollowUp = true },
                Conditions = new("compare")
                {
                    Ref = "source.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = role == "attacker" ? "attack.attacker" : "attack.target" })
                }
            });
        if (after)
            effects.Add(Effect("bonus", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"surge","delta":3}"""));
        var room = await Create(http, token, [.. effects],
            demo => demo with
            {
                Units = demo.Units.Select(u => u.Id == Enemy ? u with { Health = 20 } : u).ToArray(),
                Cards = demo.Cards.Select(c => c.Id == id
                    ? c with { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } }
                    : cancel.HasValue && c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) }
                    : c).ToArray()
            });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        if (cancel.HasValue)
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var actor = seat == "p1" ? red : blue;
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(red, "p2", 2, 1, token);
        var add = new { type = "card.add", defId = id, zoneId = $"{seat}-hand" };
        await actor.Apply(add, token);
        var hand = await actor.Apply(add, token);
        var cardId = hand.Zones.Single(z => z.Id == add.zoneId).Cards[0].Id;
        var manual = await actor.Do(new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = attacker.FigureIds[0] } } }, token);
        Assert.Equal(role == "attacker" ? "攻击时才能用" : "防守时才能用", manual.Error);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var result = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        async Task<TableView> FinishSurges(TableView view)
        {
            if (view.Action.Choice is null)
                return view;
            var current = view.Action.Choice.Options is null ? await red.View(v => v.Seq == view.Seq, token) : view;
            var surge = Assert.IsType<ChoiceView>(current.Action.Choice);
            Assert.Equal("surge", surge.Kind);
            return await red.Apply(new { type = "choice.resolve", choiceId = surge.Id, optionId = "finish",
                seq = current.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        }
        if (after && result.Action.Choice?.Kind == "surge")
            result = await FinishSurges(result);
        if (seat == "p1" && role == "defender")
        {
            result = await FinishSurges(result);
            Assert.Null(result.Action.Choice);
            Assert.True(Assert.Single(result.Rolls).Applied);
            return;
        }
        // 同一攻击的电和后置响应共用序号。另一方也要读到伤害结算后的视图。
        var counterpart = await blue.View(v => v.Seq == result.Seq && v.Action.Choice is not null
            && (!after || v.Rolls is [{ Applied: true }]), token);
        var visible = seat == "p1" ? result : counterpart;
        var hidden = seat == "p2" ? result : counterpart;
        Assert.Null(hidden.Action.Choice!.Options);
        Assert.Null(hidden.Action.Choice.Prompt);
        Assert.All(hidden.Zones.Single(z => z.Id == add.zoneId).Cards, c => Assert.Null(c.DefId));
        var choice = Assert.IsType<ChoiceView>(visible.Action.Choice);
        var done = await actor.Apply(new { type = "choice.resolve", choiceId = choice.Id, seq = visible.Seq,
            requestId = Guid.NewGuid().ToString("N"), optionId = accept ? "play" : "@skip" }, token);
        if (cancel.HasValue)
        {
            var pending = await blue.View(v => v.Action.Choice?.Options is not null, token);
            var prompt = pending.Action.Choice!;
            var option = prompt.Options!.Single(o => o.Id != "@skip");
            done = await blue.Apply(new { type = "choice.resolve", choiceId = prompt.Id, seq = pending.Seq,
                requestId = Guid.NewGuid().ToString("N"), optionId = cancel.Value ? option.Id : "@skip" }, token);
            Assert.Equal(cancel.Value ? 1 : 0, done.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        }
        done = await FinishSurges(done);
        Assert.Null(done.Action.Choice);
        Assert.True(Assert.Single(done.Rolls).Applied);
        var resolved = accept && cancel != true;
        Assert.Equal(resolved && !after ? 3 : 0, done.Rolls[0].Modifiers.Accuracy);
        Assert.Equal(resolved ? 3 : 0, done.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(accept ? 1 : 2, done.Zones.Single(z => z.Id == add.zoneId).Cards.Length);
        Assert.Equal(accept ? 1 : 0, done.Zones.Single(z => z.Id == $"{seat}-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == add.zoneId).Cards.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupportCommandChecksEachFigureAndBindsOnlyTheChosenUser(bool attack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        EffectDef Support(string timing, string reference, string pool) =>
            Effect("assist-" + pool, "card", card, timing,
                """{"type":"damage","target":{"kind":"self"},"amount":1}""",
                $$"""{"type":"rerollDie","pool":"{{pool}}","count":3,"choose":"{{(pool == "free" ? "required" : "oneOrMore")}}"}""") with
            {
                Source = new("card", card) { CommandResponse = "support" },
                Conditions = new("all")
                {
                    All = [new("distance") { Ref = reference, Distance = 1 },
                        new("compare") { Ref = "source.figure", Operator = "neq",
                            Value = JsonSerializer.SerializeToElement(new { @ref = reference }) }]
                }
            };
        List<EffectDef> effects = [Support(RuleTiming.AttackRoll, "attack.attacker", "attackOrDefense"),
            Support(RuleTiming.DiceRoll, "roll.figure", "free")];
        if (!attack)
            effects.Add(Effect("practice", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"roll","roller":"source.figure","dice":["aim"],"storeAs":"result","visibility":"all"}""") with
            {
                Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            });
        var room = await Create(http, token, [.. effects], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = await Place(red, "p2", 2, 1, token);
        var first = await Place(red, "p1", 1, 2, token);
        var second = await Place(red, "p1", 2, 2, token);
        await Place(red, "p1", 4, 2, token);
        await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (attack)
            view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
                target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        var hidden = await blue.View(v => v.Seq == view.Seq && v.Action.Choice is not null, token);
        Assert.Null(hidden.Action.Choice!.Options);
        Assert.Null(hidden.Action.Choice.Prompt);
        Assert.Equal([first.FigureIds[0], second.FigureIds[0], "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
        async Task Choose(string optionId) => view = await red.Apply(new { type = "choice.resolve",
            choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        await Choose(second.FigureIds[0]);
        Assert.DoesNotContain(view.Action.Choice!.Options!, o => o.Id == "finish");
        await Choose(view.Action.Choice.Options![0].Id);
        if (attack)
        {
            await Choose("finish");
            if (view.Action.Choice?.Kind == "surge")
                await Choose("finish");
        }
        Assert.Null(view.Action.Choice);
        Assert.Single(Assert.Single(view.Rolls).Dice, die => die.Rerolled);
        Assert.Equal(0, view.Figures.Single(f => f.Id == first.FigureIds[0]).Damage);
        Assert.Equal(1, view.Figures.Single(f => f.Id == second.FigureIds[0]).Damage);
        Assert.Single(view.Zones.Single(z => z.Id == "p1-discard").Cards);
    }

    private const string Unit = "p1-unit-1";
    private const string Enemy = "p2-unit-1";

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task AttackChecksSightBeforeMovingPastABlocker(bool blocked, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("approach", "scenario", "supplies", RuleTiming.AttackDeclare,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("all")
            {
                All = [new("compare") { Ref = "attack.targetSawAttackerAtActivationStart", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(false) },
                    new("compare") { Ref = "attack.targetCanSeeAttacker", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(true) }]
            }
        };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package) with
        {
            Maps = package.Maps.Select(map => map with { Edges = [],
                Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 0, 1, token);
        if (blocked)
            await Place(red, "p1", 1, 1, token);
        var target = await Place(red, "p2", 3, 1, token);
        var figureId = actor.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        await red.Apply(new { type = "figure.move", figureId, x = 2, y = 1,
            path = new[] { new { x = 1, y = 1 }, new { x = 2, y = 1 } } }, token);
        var result = await red.Apply(new { type = "attack.declare", attackerFigureId = figureId,
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        Assert.True(Assert.Single(result.Rolls).Applied);
        Assert.Equal(expected, result.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("auxiliary", 3)]
    [InlineData("regular", 0)]
    [InlineData(null, 0)]
    public async Task AttackEffectsMatchTheUnitFactionOfTheAttacker(string? faction, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var condition = new ConditionExpr("compare")
        {
            Ref = "attack.attacker.faction", Operator = "eq", Value = JsonSerializer.SerializeToElement("auxiliary")
        };
        var room = await Create(http, token, [
            Effect("declare-reward", "scenario", "supplies", RuleTiming.AttackDeclare,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with { Conditions = condition },
            Effect("finish-reward", "scenario", "supplies", RuleTiming.AttackAfter,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""") with { Conditions = condition }
        ], package =>
        {
            package = NestedAttackPackage(package);
            return package with
            {
                Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Faction = faction } : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var finished = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);

        Assert.True(Assert.Single(finished.Rolls).Applied);
        Assert.Equal(expected, finished.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task AttackTargetPreviewDistinguishesFactionsControlledByTheSameSeat()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var factionRule = Effect("faction-target-rule", "unit", Enemy, RuleTiming.AttackTargetCheck,
            """{"type":"blockAttackTarget"}""") with
        {
            Mode = "passive",
            Conditions = new("compare")
            {
                Ref = "attack.attacker.faction", Operator = "eq", Value = JsonSerializer.SerializeToElement("auxiliary")
            }
        };
        var unit = package.Units.Single(candidate => candidate.Id == Unit);
        var auxiliary = unit with { Id = "auxiliary-unit", Faction = "auxiliary" };
        var room = TestRoom(package with
        {
            Units = [.. package.Units, auxiliary],
            Maps = [new("hall", "走廊", 3, 1, ["..."], [], null), .. package.Maps],
            Effects = [factionRule]
        });
        var first = NoticeFigure("first", "first-group", "p1", auxiliary.Id, 0, 0);
        var target = NoticeFigure("target", "target-group", "p2", Enemy, 1, 0);
        var second = NoticeFigure("second", "second-group", "p1", Unit, 2, 0);
        room.Board.Figures.AddRange([first, target, second]);
        room.Board.Groups.AddRange([
            new(first.GroupId, first.Owner, first.UnitDefId, "支援组", false, [first.Id]),
            new(target.GroupId, target.Owner, target.UnitDefId, "防守组", false, [target.Id]),
            new(second.GroupId, second.Owner, second.UnitDefId, "守卫组", false, [second.Id])
        ]);

        var actions = new BoardActions(room, room.Board, "p1", default);
        Assert.DoesNotContain(target.Id, actions.AttackOptions(first).Targets);
        Assert.Contains(target.Id, actions.AttackOptions(second).Targets);
    }

    [Fact]
    public void WeaponTraitSelectorMatchesOnlyWeaponsWithThatTrait()
    {
        var pistol = new AttackWeapon("pistol-card", "pistol-instance", "手枪",
            new(new AttackDef("ranged", ["aim"])) { Traits = ["pistol", "sidearm"] }, "pistol-def");
        var rifle = new AttackWeapon("rifle-card", "rifle-instance", "步枪",
            new(new AttackDef("ranged", ["aim"])) { Traits = ["rifle"] }, "rifle-def");

        Assert.True(pistol.Matches("trait:pistol"));
        Assert.False(rifle.Matches("trait:pistol"));
        Assert.True(pistol.Matches("pistol-def"));
        Assert.True(pistol.Matches("ranged"));
    }

    [Fact]
    public void NestedAttackResultStoresTheSelectedWeaponInstance()
    {
        var effect = Effect("nested-attack", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"extraAttack","attacker":{"kind":"self"}}""");
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", null);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "activation", null), new("p1"));

        EffectRuntime.StoreNestedAttackResult(state, "first", new()
        {
            ["weaponCardId"] = JsonSerializer.SerializeToElement("weapon-instance")
        });

        Assert.Equal("weapon-instance", state.Values["first.weaponCardId"].GetString());
    }

    [Fact]
    public async Task TargetSpecCanKeepHealthyFiguresTiedForMinimumDamage()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        room.Board.Story!.HeroGroups.Add("hero-a");
        room.Board.Story.HeroGroups.Add("hero-b");
        room.Board.Story.HeroGroups.Add("hero-c");
        room.Board.Story.HeroGroups.Add("hero-d");
        room.Board.Figures.AddRange([
            NoticeFigure("hero-a-figure", "hero-a", "p2", Enemy, 1, 1) with { Damage = 1 },
            NoticeFigure("hero-b-figure", "hero-b", "p2", Enemy, 2, 1) with { Damage = 1 },
            NoticeFigure("hero-c-figure", "hero-c", "p2", Enemy, 3, 1) with { Damage = 2 },
            NoticeFigure("hero-d-figure", "hero-d", "p2", Enemy, 4, 1) with
            {
                Damage = 0,
                Flags = new() { ["wounded"] = true }
            }
        ]);
        var effect = Effect("minimum-target", "scenario", "supplies", RuleTiming.ActivationStart);
        var source = new ActiveEffect("minimum-target", RuleHookScope.P1, 0, effect, "演习效果", "p1", null);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "activation", null), new("p1"));
        var execution = new EffectExecution(new(room, room.Board, "p1", null, new RuleHooks(), new("minimum-target")), state);
        var target = new TargetSpec("enemy")
        {
            ObjectKind = "hero",
            HealthyOnly = true,
            LowestBy = "damage"
        };

        Assert.True(execution.Matches(new("hasTargets") { Target = target with { MinCount = 2 } }));
        Assert.False(execution.Matches(new("hasTargets") { Target = target with { MinCount = 3 } }));
    }

    [Fact]
    public async Task EffectConditionCanMatchAUnitTagSharedByTwoReferences()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var firstUnit = package.Units.Single(unit => unit.Id == Unit) with { Tags = ["shared", "first-only"] };
        var secondUnit = package.Units.Single(unit => unit.Id == Enemy) with { Tags = ["shared", "second-only"] };
        var unrelatedUnit = secondUnit with { Id = "unrelated-unit", Tags = ["unrelated"] };
        package = package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => firstUnit,
                Enemy => secondUnit,
                _ => unit
            }).Append(unrelatedUnit).ToArray()
        };
        var condition = JsonSerializer.Deserialize<ConditionExpr>(
            """{"type":"sharedTag","ref":"attack.attacker","otherRef":"attack.target"}""", Database.Json)!;
        var effect = Effect("shared-tag-condition", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
            with { Conditions = condition };
        PackageValidation.Validate(package with { Effects = [effect] });

        var room = TestRoom(package);
        var first = NoticeFigure("first", "first-group", "p1", Unit, 1, 1);
        var second = NoticeFigure("second", "second-group", "p2", Enemy, 2, 1);
        var unrelated = NoticeFigure("unrelated", "unrelated-group", "p2", unrelatedUnit.Id, 3, 1);
        room.Board.Figures.AddRange([first, second, unrelated]);
        room.Board.Groups.AddRange([
            new(first.GroupId, first.Owner, Unit, "第一组", false, [first.Id]),
            new(second.GroupId, second.Owner, Enemy, "第二组", false, [second.Id]),
            new(unrelated.GroupId, unrelated.Owner, unrelatedUnit.Id, "其他组", false, [unrelated.Id])
        ]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", null);
        var trigger = new RuleTrigger(RuleTiming.ActivationStart, "activation", null);
        var state = new EffectContinuation(source, trigger, new("p1", Values: []))
        {
            Values = EffectRuntime.Fields(("attack.attacker", first.Id), ("attack.target", second.Id))
        };
        var context = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new(effect.Id));
        var execution = new EffectExecution(context, state);

        Assert.True(execution.Matches(condition));
        Assert.False(execution.Matches(condition with { OtherRef = "unrelated" }));
        Assert.False(execution.Matches(condition with { Ref = "missing" }));
        Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with
        {
            Effects = [effect with { Conditions = condition with { OtherRef = null } }]
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneSpaceMeansAdjacentEvenFromALookoutSpace(bool wall)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = TestRoom((await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!);
        var map = room.Board.Map with
        {
            LookoutCells = [[1, 1]],
            Edges = wall ? [new("v:2,0", "wall", false), new("v:2,1", "wall", false), new("v:2,2", "wall", false)] : []
        };
        room = room with { Board = room.Board with { Map = map } };
        room.Board.Figures.AddRange([
            NoticeFigure("scout", "scouts", "p1", Unit, 1, 1), NoticeFigure("rival", "rivals", "p2", Enemy, 2, 1)
        ]);
        var effect = Effect("reach", "unit", Unit, RuleTiming.ActivationStart);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", "scout");
        var values = new Dictionary<string, JsonElement> { ["attack.target"] = JsonSerializer.SerializeToElement("rival") };
        var execution = new EffectExecution(new(room, room.Board, "p1", null, new RuleHooks(), new("reach")),
            new(source, new(RuleTiming.ActivationStart, "activation", null), new("p1", "scout", Values: values)));
        bool Has(TargetSpec target) => execution.Matches(new("hasTargets") { Target = target });
        bool Near(int spaces) => execution.Matches(new("distance") { Ref = "attack.target", Distance = spaces });
        TargetSpec rival = new("range") { ObjectKind = "figure", Relation = "enemy" };

        Assert.Equal(!wall, Has(rival with { Range = 1 }));
        Assert.Equal(!wall, Has(new("adjacent") { ObjectKind = "figure", Relation = "enemy" }));
        Assert.Equal(!wall, Near(1));
        Assert.True(Has(rival with { Range = 2 }));
        Assert.True(Near(2));

        // 爆破也只到相邻的格。写明 2 格以上的按数格。
        var actions = new BoardActions(room, room.Board, "p1", default);
        List<AttackTarget> Blast(int radius) => [.. actions.BlastTargets(new("figure", "scout"), new(1, 1), radius)];
        Assert.Equal(!wall, Blast(1).Contains(new("figure", "rival")));
        Assert.Contains(new("figure", "rival"), Blast(2));

        // 标记物的控制权同样看同格或相邻。
        var beacon = new TokenView("beacon", null, "信标", "#806040", 1, 1, true, null);
        room.Board.Tokens.Add(beacon);
        room.Board.Figures.RemoveAll(figure => figure.Id == "scout");
        Assert.Equal(wall ? null : "p2", TableGeometry.TokenController(room, room.Board, beacon, TableGeometry.For(room.Board, room.Package)));
    }

    [Theory]
    [InlineData(true, "p1")]
    [InlineData(true, "p2")]
    [InlineData(false, "p1")]
    public async Task MissionFigureBlocksLandingAndSightButOnlyHostilesContest(bool hostile, string seat)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(demo with
        {
            Tokens = [new("guard", "守卫", "#806040", null) { NeutralFigure = !hostile, HostileFigure = hostile }]
        });
        var board = room.Board;
        var scout = NoticeFigure("scout", "scouts", seat, Unit, 1, 1);
        board.Figures.Add(scout);
        var beacon = new TokenView("beacon", null, "信标", "#806040", 1, 1, true, null);
        board.Tokens.Add(beacon);
        board.Tokens.Add(new("guard-1", "guard", "守卫", "#806040", 2, 1, true, null));
        var geometry = TableGeometry.For(board, room.Package);
        var from = MeasureTarget.ForFigure(scout.Id);
        Assert.True(geometry.HasSight(from, MeasureTarget.At(new(2, 1))));
        Assert.False(geometry.HasSight(from, MeasureTarget.At(new(3, 1))));
        var through = ActionEngine.Movement(room, board, scout).Reach(3).Single(r => r.Cell == new Cell(2, 1));
        Assert.False(through.CanEnd);
        Assert.Equal(hostile ? 2 : 1, through.Cost);
        Assert.Equal(hostile ? null : seat, TableGeometry.TokenController(room, board, beacon, geometry));
        Assert.Equal(hostile ? null : seat, TableGeometry.RegionController(room, board,
            new("camp", "营地", null, [[1, 1], [2, 1]], null)));
        board.Tokens.RemoveAt(1);
        Assert.Equal(seat, TableGeometry.TokenController(room, board, beacon, TableGeometry.For(board, room.Package)));
    }

    [Fact]
    public async Task FriendlyObserverCountIncludesTheDestinationOnlyWhenSelfIsAllowed()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = TestRoom((await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!);
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "group", "p1", Unit, 1, 1), NoticeFigure("ally", "group", "p1", Unit, 2, 1)
        ]);
        var effect = Effect("observe", "unit", Unit, RuleTiming.ActivationStart);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "观察", "p1", "actor");
        var values = EffectRuntime.Fields(("attack.target", "ally"));
        var execution = new EffectExecution(new(room, room.Board, "p1", null, new RuleHooks(), new("observe")),
            new(source, new(RuleTiming.ActivationStart, "activation", null), new("p1", "actor", Values: values)));
        bool Has(TargetSpec target) => execution.Matches(new("hasTargets") { Target = target });
        TargetSpec observers = new("ally") { ObjectKind = "figure", LineOfSightTo = "attack.target", IncludeSelf = true };
        Assert.True(Has(observers with { MinCount = 2 }));
        Assert.False(Has(observers with { MinCount = 3 }));
        Assert.False(Has(observers with { IncludeSelf = false }));
        Assert.False(Has(observers with { ExcludeRef = "attack.target", MinCount = 2 }));
    }

    [Fact]
    public async Task TargetSpecFiltersCurrentConditionCategoryAndAdjustedEndurance()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with
        {
            Units = demo.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray(),
            Conditions = [
                new("impeded", "受阻", "#805040") { Category = "harmful" },
                new("strengthened", "振奋", "#406080") { Category = "beneficial" }
            ]
        };
        var room = TestRoom(package) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        room.Board.Story!.HeroGroups.UnionWith(["hero-a", "hero-b", "hero-c"]);
        room.Board.Figures.AddRange([
            NoticeFigure("hero-a-figure", "hero-a", "p2", Enemy, 1, 1) with { Strain = 4, Conditions = ["impeded"] },
            NoticeFigure("hero-b-figure", "hero-b", "p2", Enemy, 2, 1) with { Strain = 4, Conditions = ["impeded"] },
            NoticeFigure("hero-c-figure", "hero-c", "p2", Enemy, 3, 1) with { Strain = 2, Conditions = ["strengthened"] },
            NoticeFigure("patrol-figure", "patrol", "p2", Enemy, 4, 1) with { Conditions = ["impeded"] }
        ]);
        room.Board.Effects.Stats.Add(new("hero-a-figure", "strain", 1, "task", "practice"));
        var effect = Effect("filter-target", "scenario", "supplies", RuleTiming.ActivationStart);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", null);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "activation", null), new("p1"));
        var execution = new EffectExecution(new(room, room.Board, "p1", null, new RuleHooks(), new("filter-target")), state);
        var target = new TargetSpec("enemy") { ObjectKind = "figure", StrainBelowEndurance = true, HasConditionCategory = "harmful" };

        Assert.True(execution.Matches(new("hasTargets") { Target = target }));
        Assert.False(execution.Matches(new("hasTargets") { Target = target with { MinCount = 2 } }));
        Assert.True(execution.Matches(new("hasTargets") { Target = target with { StrainBelowEndurance = null, MinCount = 3 } }));
        Assert.True(execution.Matches(new("hasTargets") { Target = target with { HasConditionCategory = null, MinCount = 2 } }));
        var wounded = target with { MinDamage = 1 };
        Assert.False(execution.Matches(new("hasTargets") { Target = wounded }));
        room.Board.Figures[0] = room.Board.Figures[0] with { Damage = 1 };
        Assert.True(execution.Matches(new("hasTargets") { Target = wounded }));
        Assert.False(execution.Matches(new("hasTargets") { Target = wounded with { MinDamage = 2 } }));
        room.Board.Effects.Stats.Clear();
        Assert.False(execution.Matches(new("hasTargets") { Target = target }));
    }

    [Theory]
    [InlineData(3, 0, 4, 3)]
    [InlineData(3, 1, 5, 4)]
    [InlineData(4, 0, 4, 4)]
    [InlineData(4, 1, 5, 5)]
    public async Task FlippingTheHeroEitherWayTrimsStrainByTheAdjustedEndurance(
        int woundedEndurance, int bonus, int strain, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(demo with
        {
            Units = demo.Units.Select(unit => unit.Id == Enemy ? unit with
            {
                Health = 8, Strain = 4, Wounded = new(6, woundedEndurance, null, null, null, null, null, null, null)
            } : unit).ToArray()
        }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        room.Board.Story!.HeroGroups.Add("hero");
        room.Board.Figures.Add(NoticeFigure("hero-figure", "hero", "p2", Enemy, 1, 1) with { Strain = strain, Damage = 8 });
        if (bonus > 0)
            room.Board.Effects.Stats.Add(new("hero-figure", "strain", bonus, "task", "practice"));

        var wounded = FigureDamage.ResolveDefeat(room, room.Board, room.Board.Figures[0]).Figure;
        Assert.True(wounded.IsWounded);
        Assert.Equal(expected, wounded.Strain);
        var restored = FigureDamage.RestoreHeroFace(
            new(room, room.Board, "p2", null, new RuleHooks(), new("restore")), wounded, null, null);
        Assert.False(restored.IsWounded);
        Assert.Equal(expected, restored.Strain);
    }

    [Fact]
    public async Task AttackWindowExposesActualRollValuesToFollowupEffects()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("attack-result-reward", "scenario", "supplies", RuleTiming.AttackAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":{"ref":"attack.netDamage"}}""");
        var room = TestRoom(package with { Effects = [effect] });
        PackageValidation.Validate(room.Package);
        room.Board.Rolls.Add(new RollView("attack-1", 1, "p1", "attack", "演习攻击", null, null,
            null, [], new(0, 0, 0, 0, 0, 0, 0, []),
            new(4, 3, 5, 2, 1, 0, 2, 3, true), true));
        var context = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("values"));
        var window = EffectRuntime.ReadWindow(context,
            new RuleTrigger(RuleTiming.AttackAfter, "attack-1", JsonSerializer.SerializeToElement(
                new EffectWindow(AttackId: "attack-1"), Database.Json)));

        Assert.Equal(4, window.Values!["attack.damage"].GetInt32());
        Assert.Equal(3, window.Values["attack.netDamage"].GetInt32());
        Assert.Equal(2, window.Values["attack.netSurge"].GetInt32());
        Assert.True(window.Values["attack.hit"].GetBoolean());

        EffectRuntime.Enqueue(context, RuleTiming.AttackAfter, "attack-1", new(AttackId: "attack-1"));
        context.Drain();

        Assert.Equal(3, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task CardDiscardResponseCanMoveTheSameEventCardInstance()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("move-event-card", "card", "practice-holder", RuleTiming.CardDiscard,
            """{"type":"card.move","card":"card.id","destination":"source.cardZone"}""");
        var room = await Create(http, token, [effect], package => package with
        {
            Cards = [.. package.Cards,
                new("practice-holder", "Practice Holder", "奖励", 0, null, null, "p2"),
                new("practice-event", "Practice Event", "奖励", 0, null, null, "p2")]
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p2", token);
        var setup = await red.Apply(new { type = "card.add", defId = "practice-holder", zoneId = "p2-play" }, token);
        var holderId = Assert.Single(setup.Zones.Single(zone => zone.Id == "p2-play").Cards).Id;
        setup = await red.Apply(new { type = "card.add", defId = "practice-event", zoneId = "p2-hand" }, token);
        var cardId = Assert.Single(setup.Zones.Single(zone => zone.Id == "p2-hand").Cards).Id;

        var moved = await red.Apply(new { type = "card.move", cardId, toZoneId = "p2-discard" }, token);

        Assert.DoesNotContain(moved.Zones.Single(zone => zone.Id == "p2-discard").Cards, card => card.Id == cardId);
        Assert.Contains(moved.Zones.Single(zone => zone.Id == "p2-play").Cards,
            card => card.Id == holderId);
        Assert.Contains(moved.Zones.Single(zone => zone.Id == "p2-play").Cards,
            card => card.Id == cardId && card.FaceUp);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Contains(undone.Zones.Single(zone => zone.Id == "p2-hand").Cards, card => card.Id == cardId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EffectCanPayAnAdditionalResourceBeforeReturningRolledIcons(bool sameTracker)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("resource-roll", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"roll","dice":["aim"],"storeAs":"result"}""",
            """{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"result.damage"}}""") with
        {
            Cost = new("vp-p1", 1) { Resource = sameTracker ? new("vp-p1", 1, "p1") : new("vp-p2", 1, "p2") }
        };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Trackers[0] = room.Board.Trackers[0] with { Value = 3 };
        room.Board.Trackers.Add(new("vp-p2", "胜利分", "p2", 2));
        PackageValidation.Validate(room.Package);
        var context = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("resource-roll"));
        EffectRuntime.Enqueue(context, RuleTiming.ActivationStart, "activation", new());
        context.Drain();

        Assert.Equal(sameTracker ? 1 : 2, context.Logs.Count(entry => entry.Type == "effect.cost"
            && entry.Audience is null or "all"));
        var die = Assert.Single(Assert.Single(room.Board.Rolls).Dice);
        var rolledDamage = package.Dice.Single(item => item.Id == die.DieId).Faces[die.Face].Damage;
        Assert.Equal((sameTracker ? 1 : 2) + rolledDamage, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        // 没写给谁看的掷骰只有掷的一方看得到，日志也一样。
        var rolled = Assert.Single(context.Logs, entry => entry.Type == "effect.roll");
        Assert.Equal("p1", rolled.Audience);
        Assert.Contains(rolledDamage > 0 ? $"{rolledDamage}【伤害】" : "掷出", rolled.Text);
        Assert.Equal(sameTracker ? 2 : 1, room.Board.Trackers.Single(item => item.Id == "vp-p2").Value);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public async Task SharedResourceCostRequiresTheCombinedBalance(int balance, bool canPay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("shared-resource-cost", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"roll","dice":["aim"],"storeAs":"result"}""") with
        {
            Mode = "activated",
            Cost = new("vp-p1", 1) { Resource = new("vp-p1", 1, "p1"), Optional = true }
        };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await red.Apply(new { type = "tracker.set", trackerId = "vp-p1", value = balance }, token);
        var group = await Place(red, "p1", 1, 1, token);
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var option = table.Action.Available.SingleOrDefault(item => item.Type == "effect.activate");

        Assert.Equal(canPay, option is not null);
        if (option is not null)
        {
            table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
            Assert.Contains(table.Action.Choice!.Options!, item => item.Id == "pay");
            table = await red.Apply(Choose(table, "pay"), token);
            Assert.Equal(0, table.Trackers.Single(item => item.Id == "vp-p1").Value);
            Assert.Single(table.Rolls);
        }
        else
        {
            Assert.Null(table.Action.Choice);
            Assert.Equal(balance, table.Trackers.Single(item => item.Id == "vp-p1").Value);
        }
    }

    [Fact]
    public async Task InteractionEffectContinuesWithMovementAfterOpeningDoor()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var interactThenMove = Effect("interact-then-move", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"interact","target":{"kind":"range","objectKind":"door","range":1,"anchor":"source.figure"}}""",
            """{"type":"move","target":{"kind":"self"},"destination":{"x":6,"y":4}}""") with
        {
            Mode = "activated",
            Cost = new("action", 1)
        };
        var afterInteraction = Effect("interaction-after-reward", "unit", Unit, RuleTiming.InteractAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var roomId = await Create(http, token, [interactThenMove, afterInteraction]);
        await using var red = new TableSession(app);
        await red.Join(roomId, "守卫", "p1", token);
        var group = await Place(red, "p1", 5, 4, token);
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var effect = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");

        table = await red.Apply(new { type = "effect.activate", effectId = effect.Id }, token);

        var figure = Assert.Single(table.Figures, item => item.Id == group.FigureIds[0]);
        Assert.Equal((6, 4), (figure.X, figure.Y));
        Assert.True(Assert.Single(table.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.Equal(1, table.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.Null(table.Action.Choice);
    }

    [Fact]
    public async Task InteractionChoiceRunsResponsesBeforeContinuingTheEffect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var interactThenMove = Effect("choose-interact-then-move", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"chooseInteract"}""",
            """{"type":"move","target":{"kind":"self"},"destination":{"x":6,"y":4}}""") with
        {
            Mode = "activated",
            Cost = new("action", 1)
        };
        var respond = Effect("respond-to-interaction", "unit", Unit, RuleTiming.InteractAfter,
            """{"type":"choose","choiceId":"report","source":[{"id":"report","label":"报告"}],"required":true,"prompt":"选择报告"}""",
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var roomId = await Create(http, token, [interactThenMove, respond], package => package with
        {
            Maps = [package.Maps[0] with
            {
                Edges =
                [
                    new("v:6,4", "door", false),
                    new("h:5,5", "door", false),
                    new("v:5,4", "door", false) { OpenSeats = ["p2"] },
                    new("v:8,8", "door", false)
                ]
            }]
        });
        await using var red = new TableSession(app);
        await red.Join(roomId, "守卫", "p1", token);
        var group = await Place(red, "p1", 5, 4, token);
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var effect = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");

        table = await red.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        Assert.Equal("interact.choose", table.Action.Choice!.Kind);
        Assert.Equal(2, table.Action.Choice.Options!.Length);
        Assert.Equal(5, table.Figures.Single(item => item.Id == group.FigureIds[0]).X);

        table = await red.Apply(Choose(table, table.Action.Choice.Options![0].Id), token);
        Assert.True(table.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.False(table.Map.Edges.Single(edge => edge.Id == "h:5,5").Open);
        Assert.Equal(5, table.Figures.Single(item => item.Id == group.FigureIds[0]).X);
        Assert.Equal("effect", table.Action.Choice!.Kind);

        table = await red.Apply(Choose(table, "report"), token);
        var figure = table.Figures.Single(item => item.Id == group.FigureIds[0]);
        Assert.Equal((6, 4), (figure.X, figure.Y));
        Assert.Equal(1, table.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.Null(table.Action.Choice);
    }

    [Theory]
    [InlineData("interact:v:6,4")]
    [InlineData("damage:h:5,5")]
    [InlineData(null)]
    public async Task AdjacentDoorActionChecksBothBranchesBeforePayingCardCost(string? selection)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = new CardDef("door-tool", "开门工具", "commanderClass", 0, null, null, null);
        var effect = Effect("adjacent-door-action", "card", card.Id, RuleTiming.ActivationStart,
            """{"type":"chooseDoorAction","damage":2}""") with
        {
            Cost = new() { Exhaust = true, Optional = true }
        };
        package = package with
        {
            Cards = [.. package.Cards, card],
            Effects = [effect],
            Maps = [package.Maps[0] with
            {
                Edges =
                [
                    new("v:6,4", "door", selection is null),
                    new("h:5,5", "door", false) { OpenSeats = ["p2"] },
                    new("v:8,8", "door", false)
                ]
            }]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var figure = NoticeFigure("operator", "operators", "p1", Unit, 5, 4);
        room.Board.Figures.Add(figure);
        room.Board.Groups.Add(new(figure.GroupId, "p1", Unit, "操作组", false, [figure.Id]));
        var play = room.Board.Zones.Single(zone => zone.Id == "p1-play");
        play.Cards.Add(new("tool", card.Id, true, false));
        if (selection is not null)
            room.Board.DoorObjects.Add("h:5,5", new("h:5,5", 3, 0, false));
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var batch = new RuleBatch("door-action");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "door-action", new("p1", figure.Id));
        rules.Drain();

        Assert.False(play.Cards[0].Exhausted);
        if (selection is null)
        {
            Assert.Null(batch.Choice);
            return;
        }

        Assert.Contains(Assert.IsType<PendingChoice>(batch.Choice).Options, option => option.Id == "pay");
        rules.Resolve("pay");
        rules.Drain();
        Assert.Equal(new[] { "damage:h:5,5", "interact:v:6,4" },
            Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id).Order());
        rules.Resolve(selection);
        rules.Drain();

        Assert.True(play.Cards[0].Exhausted);
        Assert.Equal(selection.StartsWith("interact:"), room.Board.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Equal(selection.StartsWith("damage:") ? 2 : 0, room.Board.DoorObjects["h:5,5"].Damage);
        Assert.Null(batch.Choice);
    }

    [Theory]
    [InlineData(""" "kind":"adjacent" """, false, 2)]
    [InlineData(""" "kind":"adjacent","tokensOnly":true """, false, 0)]
    [InlineData(""" "kind":"range","range":2 """, true, 2)]
    public async Task DamageableTargetsIncludeClosedDoorsWithHealth(string filter, bool reachesFar, int enemyDamage)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        package = package with
        {
            Effects = [Effect("shockwave", "unit", Unit, RuleTiming.ActivationStart,
                $$"""{"type":"forEachTarget","limit":8,"target":{"objectKind":"damageable","excludeRef":"source.figure",{{filter}}},"operations":[{"type":"damage","amount":2}]}""")],
            Maps = [package.Maps[0] with
            {
                Edges =
                [
                    new("h:5,5", "door", false), // 与棋子共边
                    new("h:5,3", "door", false), // 隔一格，不算相邻
                    new("v:5,5", "door", true),
                    new("v:6,4", "door", false) // 没有生命值
                ]
            }]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var figure = NoticeFigure("source", "sources", "p1", Unit, 5, 4);
        var enemy = NoticeFigure("enemy", "enemies", "p2", "p2-unit-1", 4, 4);
        room.Board.Figures.AddRange([figure, enemy]);
        room.Board.Groups.Add(new(figure.GroupId, "p1", Unit, "爆破组", false, [figure.Id]));
        room.Board.Groups.Add(new(enemy.GroupId, "p2", enemy.UnitDefId, "敌方", false, [enemy.Id]));
        room.Board.DoorObjects.Add("h:5,5", new("h:5,5", 2, 0, false));
        room.Board.DoorObjects.Add("h:5,3", new("h:5,3", 5, 0, false));
        room.Board.DoorObjects.Add("v:5,5", new("v:5,5", 5, 0, false));
        var hooks = new RuleHooks();
        BoardActions.RegisterInteractionHooks(hooks);
        var batch = new RuleBatch("door-damage");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "door-damage", new("p1", figure.Id));
        rules.Drain();

        Assert.DoesNotContain(room.Board.Map.Edges, edge => edge.Id == "h:5,5"); // 生命耗尽，门被移走
        Assert.Equal(reachesFar ? 2 : 0, room.Board.DoorObjects["h:5,3"].Damage);
        Assert.Equal(0, room.Board.DoorObjects["v:5,5"].Damage);
        Assert.False(room.Board.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Equal(enemyDamage, room.Board.Figures.Single(item => item.Id == enemy.Id).Damage);
    }

    [Fact]
    public async Task InteractionChoiceIsUnavailableWhenNoTargetRemains()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var interact = Effect("choose-interact", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"chooseInteract","figure":"activation.figure"}""") with
        {
            Mode = "activated",
            Cost = new("action", 1)
        };
        var roomId = await Create(http, token, [interact]);
        await using var red = new TableSession(app);
        await red.Join(roomId, "守卫", "p1", token);
        var group = await Place(red, "p1", 5, 4, token);
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var effect = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");

        table = await red.Apply(new { type = "effect.activate", effectId = effect.Id }, token);

        Assert.True(table.Map.Edges.Single(edge => edge.Id == "v:6,4").Open);
        Assert.Null(table.Action.Choice);
        Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
        Assert.Equal(1, table.Action.ActionsLeft);
    }

    [Fact]
    public async Task InteractionEffectCanFinishAsItsLastStep()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var interactOnly = Effect("interact-only", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"interact","target":{"kind":"range","objectKind":"door","range":1,"anchor":"source.figure"}}""") with
        {
            Mode = "activated",
            Cost = new("action", 1)
        };
        var afterInteraction = Effect("interaction-after-last-step", "unit", Unit, RuleTiming.InteractAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var roomId = await Create(http, token, [interactOnly, afterInteraction]);
        await using var red = new TableSession(app);
        await red.Join(roomId, "守卫", "p1", token);
        var group = await Place(red, "p1", 5, 4, token);
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var effect = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");

        table = await red.Apply(new { type = "effect.activate", effectId = effect.Id }, token);

        Assert.True(Assert.Single(table.Map.Edges, edge => edge.Id == "v:6,4").Open);
        Assert.Equal(1, table.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.Null(table.Action.Choice);
    }

    [Fact]
    public async Task FigureInOpponentDeploymentZoneTransfersScoreOncePerEffectTask()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("deployment-zone-score", "unit", Unit, RuleTiming.RoundEnd,
            """
            {"type":"sequence","operations":[
              {"type":"markOnce","key":"score-transfer","scope":"task","per":"effect","limit":1},
              {"type":"transferScore","amount":2}
            ]}
            """) with
        {
            Conditions = new("deploymentZone") { ZoneOwner = "opponent" }
        };
        var scenario = package.Scenarios.First(item => item.Id == "supplies") with
        {
            Zones = [new("p1", "蓝方部署区", [[0, 0]]), new("p2", "红方部署区", [[2, 1]])]
        };
        var room = TestRoom(package with { Effects = [effect], Scenarios = package.Scenarios
            .Select(item => item.Id == scenario.Id ? scenario : item).ToArray() });
        room.Board.Trackers.Add(new("vp-p2", "胜利分", "p2", 3));
        room.Board.Figures.AddRange([
            NoticeFigure("in-zone-a", "group-a", "p1", Unit, 1, 1) with { W = 2 },
            NoticeFigure("in-zone-b", "group-b", "p1", Unit, 2, 1),
            NoticeFigure("own-zone", "group-c", "p2", Unit, 2, 1)
        ]);
        PackageValidation.Validate(room.Package);

        void ResolveRoundEnd(string batchId)
        {
            var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new(batchId));
            EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, batchId, new(Seat: "p1"));
            rules.Drain();
        }

        ResolveRoundEnd("first-round-end");
        Assert.Equal(2, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p2").Value);

        ResolveRoundEnd("repeated-round-end");
        Assert.Equal(2, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p2").Value);
    }

    [Fact]
    public async Task MarkOnceCanBeSharedByGroupAndExpiresAtRoundEnd()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("group-round-limit", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"sequence","operations":[
              {"type":"markOnce","key":"special","scope":"round","per":"group","limit":1},
              {"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}
            ]}
            """);
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Figures.AddRange([
            NoticeFigure("first", "group-a", "p1", Unit, 1, 1),
            NoticeFigure("second", "group-a", "p1", Unit, 2, 1),
            NoticeFigure("other-group", "group-b", "p1", Unit, 3, 1)
        ]);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("group-round-limit"));

        void RunFrom(string figureId)
        {
            var source = new ActiveEffect($"instance:{figureId}", RuleHookScope.P1, 0, effect,
                "演习能力", "p1", figureId);
            var state = new EffectContinuation(source,
                new(RuleTiming.ActivationStart, $"activation:{figureId}:{room.Board.Round}", null, "p1"),
                new("p1", FigureId: figureId, Values: []));
            state.Steps.Add(new(effect.Operations[0], null));
            new EffectExecution(rules, state).Continue();
        }

        RunFrom("first");
        RunFrom("second");

        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);

        RunFrom("other-group");

        Assert.Equal(2, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(2, room.Board.Effects.Marks.Count);

        room.Board.Round++;
        EffectRuntime.Expire(room, room.Board);
        Assert.Empty(room.Board.Effects.Marks);
        RunFrom("second");

        Assert.Equal(3, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Single(room.Board.Effects.Marks);
    }

    [Fact]
    public async Task RoundStartCanSuppressSelectedFigureAbilitiesUntilNextRound()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var training = Effect("practice-training", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var interaction = Effect("practice-interaction", "unit", Unit, RuleTiming.InteractCheck,
            """{"type":"blockInteraction","target":{"kind":"self"}}""") with { Mode = "passive" };
        var suppression = Effect("round-training", "unit", Unit, RuleTiming.RoundStart,
            """{"type":"suppressAbilities","effectIds":["practice-training","practice-interaction"],"target":{"kind":"self"}}""");
        var room = TestRoom(package with { Effects = [training, interaction, suppression] });
        room.Board.Figures.Add(NoticeFigure("trainee", "practice-group", "p1", Unit, 1, 1));
        PackageValidation.Validate(room.Package);

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("round-start"));
        EffectRuntime.Enqueue(rules, RuleTiming.RoundStart, "round-start",
            new(Seat: "p1", FigureId: "trainee"));
        rules.Drain();

        Assert.Equal(2, room.Board.Effects.SuppressedAbilities.Count);
        room.Board.Figures.Add(NoticeFigure("other-trainee", "other-practice-group", "p1", Unit, 2, 1));
        var activationTrigger = new RuleTrigger(RuleTiming.ActivationStart, "blocked-activation",
            JsonSerializer.SerializeToElement(new EffectWindow("p1", "trainee"), Database.Json), "p1");
        Assert.DoesNotContain(EffectRuntime.Discover(rules, activationTrigger),
            item => item.FigureId == "trainee" && item.Definition.Id == "practice-training");
        var otherActivation = activationTrigger with
        {
            Key = "other-activation",
            Data = JsonSerializer.SerializeToElement(new EffectWindow("p1", "other-trainee"), Database.Json)
        };
        Assert.Contains(EffectRuntime.Discover(rules, otherActivation), item => item.Definition.Id == "practice-training");
        var interactTrigger = new RuleTrigger(RuleTiming.InteractCheck, "blocked-interaction",
            JsonSerializer.SerializeToElement(new EffectWindow("p1", "trainee"), Database.Json), "p1");
        Assert.DoesNotContain(EffectRuntime.Discover(rules, interactTrigger),
            item => item.FigureId == "trainee" && item.Definition.Id == "practice-interaction");
        var otherInteract = interactTrigger with
        {
            Key = "other-interact",
            Data = JsonSerializer.SerializeToElement(new EffectWindow("p1", "other-trainee"), Database.Json)
        };
        Assert.Contains(EffectRuntime.Discover(rules, otherInteract),
            item => item.FigureId == "other-trainee" && item.Definition.Id == "practice-interaction");

        room.Board.Round++;
        EffectRuntime.Expire(room, room.Board);
        Assert.Empty(room.Board.Effects.SuppressedAbilities);
        Assert.Contains(EffectRuntime.Discover(rules, interactTrigger),
            item => item.FigureId == "trainee" && item.Definition.Id == "practice-interaction");
    }

    [Fact]
    public async Task AdjacentDefendersShareOneResponsePerAttackAcrossBatchResume()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        EffectDef Response(string id, string unit, string key) =>
            Effect(id, "unit", unit, RuleTiming.DefenseResolve,
                $$"""{"type":"markOnce","key":"{{key}}","scope":"attack","per":"shared","limit":1}""",
                """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""") with
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                    {"type":"all","all":[
                      {"type":"hasTargets","target":{"kind":"target","objectKind":"figure","relation":"ally"}},
                      {"type":"hasTargets","target":{"kind":"adjacent","relation":"self","anchor":"attack.targetCell"}}
                    ]}
                    """, Database.Json)
            };

        const string secondUnit = "training-support";
        var room = TestRoom(package with
        {
            Units = [.. package.Units, package.Units.First(unit => unit.Id == Unit) with { Id = secondUnit }],
            Effects = [
                Response("screen-first", Unit, "defense-block"),
                Response("screen-second", secondUnit, "defense-block"),
                Response("other-response", secondUnit, "other-defense-block")
            ]
        });
        PackageValidation.Validate(room.Package);
        room.Board.Figures.AddRange([
            NoticeFigure("first", "group-a", "p1", Unit, 1, 2),
            NoticeFigure("second", "group-b", "p1", secondUnit, 2, 1),
            NoticeFigure("defender", "group-c", "p1", Unit, 2, 2) with { W = 2 },
            NoticeFigure("attacker", "group-d", "p2", Enemy, 4, 2)
        ]);

        int Responses(RuleBatch batch, string attackId, Cell targetCell, string? effectId = null)
        {
            var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
            EffectRuntime.Enqueue(rules, RuleTiming.DefenseResolve, attackId, new("p2", "attacker",
                AttackId: attackId, EffectId: effectId, Values: EffectRuntime.Fields(
                    ("attack.attacker", "attacker"), ("attack.target", "defender"),
                    ("attack.targetKind", "figure"), ("attack.targetCell", targetCell))));
            rules.Drain();
            return EffectRuntime.TakeOutputs(rules, attackId).Count(output => output.Type == "modifyRoll");
        }

        var batch = new RuleBatch("defense");
        Assert.Equal(1, Responses(batch, "attack-1", new(2, 2), "screen-first"));

        var resumed = JsonSerializer.SerializeToElement(batch, Database.Json)
            .Deserialize<RuleBatch>(Database.Json)!.Copy();
        Assert.Equal(2, Responses(resumed, "attack-2", new(2, 2)));
        Assert.Equal(1, Responses(resumed, "attack-1", new(2, 2)));
        Assert.Single(batch.SharedAttackMarks!);

        // 另一占格离第一个响应来源两格。即使紧邻防御者，仍按本次指定的格判断。
        Assert.Equal(0, Responses(new("next-defense"), "attack-3", new(3, 2), "screen-first"));
    }

    [Fact]
    public async Task TemporaryThreatLevelModifierAffectsStatusGrowthAndExpires()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("threat-boost", "scenario", "supplies", RuleTiming.MissionStart,
            """{"type":"modifyThreatLevel","delta":2,"duration":{"type":"round"}}""");
        var room = new RoomState("room", "code", "测试房间", "campaign", package with { Effects = [effect] },
            "supplies", DateTimeOffset.UtcNow, [], new(package.Maps[0], 1, "p2")
            { Trackers = [new("threat", "威胁值", "p1", 0), new("threat-level", "威胁等级", "p1", 1)] });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("threat"));
        EffectRuntime.Enqueue(rules, RuleTiming.MissionStart, "mission-start");
        rules.Drain();

        Assert.Equal(3, EffectRuntime.TrackerValue(room.Board, "threat-level"));
        Assert.Contains("按威胁等级增加 3 点威胁", ModePreset.StartStatus(room, room.Board));
        Assert.Equal(3, room.Board.Trackers.Single(item => item.Id == "threat").Value);

        room.Board.Round = 2;
        EffectRuntime.Expire(room, room.Board);
        Assert.Equal(1, EffectRuntime.TrackerValue(room.Board, "threat-level"));
    }

    [Fact]
    public async Task DeploymentGroupRestrictionExpiresAtNextRound()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package) with { Mode = "campaign" };
        var group = new GroupView("restricted", "p1", Unit, "演习部署组", false, ["restricted-figure"]);
        var figure = new FigureView("restricted-figure", group.Id, "p1", Unit, "演习棋子",
            null, null, 1, 1, 0, 0, [], [], true);
        room.Board.Groups.Add(group);
        room.Board.Figures.Add(figure);
        room.Board.Effects.DeploymentRestrictions.Add(new(group.Id, false, true, "round", "1"));

        Assert.False(StatusDeployment.Options(room.Board, package, group,
            package.Units.Single(unit => unit.Id == Unit), [figure]).Deploy);
        room.Board.Round = 2;
        EffectRuntime.Expire(room, room.Board);
        Assert.True(StatusDeployment.Options(room.Board, package, group,
            package.Units.Single(unit => unit.Id == Unit), [figure]).Deploy);
    }

    [Theory]
    [InlineData(RuleTiming.MissionStart)]
    [InlineData(RuleTiming.MissionEvent)]
    public async Task DeploymentGroupRestrictionEffectResolvesGroupReference(string timing)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("restrict-group", "scenario", "supplies", timing,
            """{"type":"setDeploymentGroupRestrictions","groupRef":"restricted","noRedeploy":true,"duration":{"type":"task"}}""");
        var room = TestRoom(package with { Effects = [effect] }) with { Mode = "campaign" };
        EffectValidation.Validate(room.Package, package.Dice.ToDictionary(die => die.Id));
        var group = new GroupView("restricted", "p1", Unit, "演习部署组", false, ["restricted-figure"]);
        var figure = new FigureView("restricted-figure", group.Id, "p1", Unit, "演习棋子",
            null, null, 1, 1, 0, 0, [], [], true);
        room.Board.Groups.Add(group);
        room.Board.Figures.Add(figure);

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("restrict-group"));
        EffectRuntime.Enqueue(rules, timing, "restrict-group");
        rules.Drain();

        Assert.False(StatusDeployment.Options(room.Board, package, group,
            package.Units.Single(unit => unit.Id == Unit), [figure]).Deploy);
    }

    [Fact]
    public async Task DefeatRestrictionReferencesOnlyTheEliminatedOpenGroupInstance()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("restrict-defeated-group", "scenario", "supplies", RuleTiming.FigureDefeated,
            """
            {"type":"setDeploymentGroupRestrictions","groupRef":"defeat.groupId","noRedeploy":true,
             "duration":{"type":"task"}}
            """) with
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"compare","ref":"defeat.lastInGroup","operator":"eq","value":true}""", Database.Json)
        };
        var room = TestRoom(package with { Effects = [effect] }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        PackageValidation.Validate(room.Package);
        var board = room.Board;
        var group = new GroupView("open-guard", "p1", Unit, "演习守卫组", false, ["first", "last"]);
        var other = new GroupView("other-guard", "p1", Unit, "另一守卫组", false, ["other"]);
        board.Groups.AddRange([group, other]);
        board.Figures.AddRange([
            NoticeFigure("first", group.Id, "p1", Unit, 1, 1) with { Health = 1 },
            NoticeFigure("last", group.Id, "p1", Unit, 2, 1) with { Health = 1 },
            NoticeFigure("other", other.Id, "p1", Unit, 3, 1) with { Health = 1 }
        ]);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("restrict-group"));

        FigureDamage.ApplyDamage(rules, "first", 1);
        rules.Drain();
        Assert.Empty(board.Effects.DeploymentRestrictions);

        FigureDamage.ApplyDamage(rules, "last", 1);
        rules.Drain();
        var restriction = Assert.Single(board.Effects.DeploymentRestrictions);
        Assert.Equal(group.Id, restriction.GroupId);
        Assert.True(restriction.NoRedeploy);
        Assert.Empty(board.Story!.Groups);
    }

    // 任务规则写“某种单位被击败后不能再部署”：只限制这种单位的组。
    [Fact]
    public async Task DefeatRestrictionCanNameTheDefeatedUnit()
    {
        const string otherUnit = "p1-unit-2";
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("restrict-named-unit", "scenario", "supplies", RuleTiming.FigureDefeated,
            """
            {"type":"setDeploymentGroupRestrictions","groupRef":"defeat.groupId","noRedeploy":true,
             "duration":{"type":"task"}}
            """) with
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                $$"""{"type":"compare","ref":"defeat.figure.unitDefId","operator":"eq","value":"{{Unit}}"}""", Database.Json)
        };
        var room = TestRoom(package with { Effects = [effect] }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        PackageValidation.Validate(room.Package);
        var board = room.Board;
        Assert.NotEqual(Unit, otherUnit);
        board.Groups.AddRange([new("other", "p1", otherUnit, "另一种守卫", false, ["second"]), new("named", "p1", Unit, "守卫", false, ["first"])]);
        board.Figures.AddRange([
            NoticeFigure("second", "other", "p1", otherUnit, 1, 1) with { Health = 1 },
            NoticeFigure("first", "named", "p1", Unit, 2, 1) with { Health = 1 }
        ]);
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("restrict-unit"));

        FigureDamage.ApplyDamage(rules, "second", 1);
        rules.Drain();
        Assert.Empty(board.Effects.DeploymentRestrictions);

        FigureDamage.ApplyDamage(rules, "first", 1);
        rules.Drain();
        Assert.Equal("named", Assert.Single(board.Effects.DeploymentRestrictions).GroupId);
    }

    [Theory]
    [InlineData(1, "activate", 0)]
    [InlineData(3, "activate", 1)]
    [InlineData(3, "@skip", 3)]
    public async Task StatusThreatResponseReducesOnlyThisIncrease(int level, string response, int gained)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [ThreatReduction("status")], mode: "campaign");
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await guard.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await guard.Apply(new { type = "tracker.set", trackerId = "threat-level", value = level }, token);
        await guard.Apply(new { type = "tracker.set", trackerId = "threat", value = 4 }, token);

        await using var hero = new TableSession(app);
        await hero.Join(room, "运输队", "p2", token);
        var started = await hero.Apply(new { type = "round.end" }, token);
        var pending = await guard.View(view => view.Seq == started.Seq, token);
        Assert.NotNull(pending.Action.Choice);
        Assert.True(started.StatusStarting);
        Assert.True(pending.StatusStarting);
        Assert.Equal("activation", pending.Phase);
        Assert.Equal(4, pending.Trackers.Single(tracker => tracker.Id == "threat").Value);
        var finished = await guard.Apply(Choose(pending, response), token);
        Assert.Null(finished.Action.Choice);
        Assert.False(finished.StatusStarting);
        Assert.Equal("status", finished.Phase);
        Assert.Equal(4 + gained, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
        var report = Assert.Single(finished.Log, entry => entry.Text.Contains($"原定 {level} 点威胁"));
        if (gained == 0)
        {
            Assert.Contains("威胁保持 4 点", report.Text);
            Assert.DoesNotContain("增加", report.Text);
        }
        else
            Assert.Contains($"增加 {gained} 点威胁，4 → {4 + gained}", report.Text);
        Assert.True((await guard.Do(new { type = "round.statusDone" }, token)).Ok);
    }

    [Theory]
    [InlineData(20, "保持 20 点")]
    [InlineData(19, "增加 1 点威胁")]
    public async Task ThreatSummaryUsesActualGainForBothSeats(int before, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var increase = Effect("reinforce", "card", "p1-card-01", RuleTiming.RoundBeforeStatus,
            """{"type":"resource","resourceId":"threat","target":"p1","delta":3}""") with { LogZh = "威胁增加 3" };
        var room = await Create(http, token, [increase], mode: "campaign");
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await guard.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await guard.Apply(new { type = "tracker.set", trackerId = "threat", value = before }, token);
        await using var hero = new TableSession(app);
        await hero.Join(room, "运输队", "p2", token);
        var started = await hero.Apply(new { type = "round.end" }, token);
        var officer = await guard.View(view => view.Seq == started.Seq, token);
        foreach (var view in new[] { started, officer })
        {
            Assert.DoesNotContain(view.Log, line => line.Text.Contains("威胁增加 3"));
            Assert.Contains(view.Log, line => line.Text.Contains("生效") && line.Text.Contains(expected));
        }
    }

    [Fact]
    public async Task EffectReadsThreatAfterTheIncreaseResponse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var increase = Effect("supply-delivery", "card", "p1-card-01", RuleTiming.RoundBeforeStatus,
            """{"type":"resource","resourceId":"threat","target":"p1","delta":3}""");
        increase = increase with
        {
            LogZh = "威胁增加 3",
            Operations = [.. increase.Operations, Effect("record", "card", "p1-card-01", RuleTiming.RoundBeforeStatus,
                """{"type":"modifyThreatLevel","delta":{"ref":"threat"},"duration":{"type":"round"}}""").Operations[0]]
        };
        var room = await Create(http, token, [increase, ThreatReduction("effect")], mode: "campaign");
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await guard.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await guard.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 1 }, token);

        await using var hero = new TableSession(app);
        await hero.Join(room, "运输队", "p2", token);
        var started = await hero.Apply(new { type = "round.end" }, token);
        var pending = await guard.View(view => view.Seq == started.Seq, token);
        Assert.NotNull(pending.Action.Choice);
        Assert.True(pending.StatusStarting);
        Assert.Equal(0, pending.Trackers.Single(tracker => tracker.Id == "threat").Value);
        var finished = await guard.Apply(Choose(pending, "activate"), token);
        Assert.Null(finished.Action.Choice);
        Assert.DoesNotContain(finished.Log, line => line.Text.Contains("威胁增加 3"));
        Assert.Contains(finished.Log, line => line.Text.Contains("生效") && line.Text.Contains("增加 1 点威胁"));
        // 效果先实收 1，再用当前威胁把等级调到 2，状态阶段随后发放 2。
        Assert.Equal(3, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Fact]
    public async Task ManualThreatAtCapDoesNotOfferReduction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [ThreatReduction("adjust")], mode: "campaign");
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await guard.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await guard.Apply(new { type = "tracker.set", trackerId = "threat", value = 19 }, token);
        var pending = await guard.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = 3 }, token);
        Assert.False(pending.StatusStarting);
        var full = await guard.Apply(Choose(pending, "activate"), token);
        Assert.Equal(20, full.Trackers.Single(tracker => tracker.Id == "threat").Value);
        var unchanged = await guard.Apply(new { type = "tracker.adjust", trackerId = "threat", delta = 3 }, token);
        Assert.Null(unchanged.Action.Choice);
        Assert.Equal(20, unchanged.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    private static EffectDef ThreatReduction(string source) =>
        Effect("supply-delay", "card", "p1-card-01", RuleTiming.ResourceBeforeIncrease,
            """{"type":"reduceResourceIncrease","amount":2}""") with
        {
            Mode = "activated",
            Conditions = new("compare") { Ref = "resource.source", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(source) }
        };

    [Theory]
    [InlineData("activate", 2)]
    [InlineData("@skip", 3)]
    public async Task BeforeStatusResponseChangesThreatBeforeCreditAndResumesAfterRestart(string response, int gained)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var heroId = Guid.NewGuid().ToString();
        var officerId = Guid.NewGuid().ToString();
        string room;
        long seq;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var effect = Effect("supply-plan", "card", "p2-card-01", RuleTiming.RoundBeforeStatus,
                """{"type":"modifyThreatLevel","delta":-1,"duration":{"type":"round"}}""") with { Mode = "activated" };
            room = await Create(http, token, [effect], mode: "campaign");
            await using var hero = new TableSession(app, heroId);
            await using var officer = new TableSession(app, officerId);
            await hero.Join(room, "斥候", "p2", token);
            await officer.Join(room, "守卫", "p1", token);
            await hero.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
            await officer.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 3 }, token);
            var pending = await hero.Apply(new { type = "round.end" }, token);
            Assert.NotNull(pending.Action.Choice?.Id);
            var visible = await officer.View(view => view.Seq == pending.Seq, token);
            Assert.Equal("p2", visible.Action.WaitingFor);
            Assert.True(pending.StatusStarting);
            Assert.True(visible.StatusStarting);
            Assert.Equal(0, visible.Trackers.Single(tracker => tracker.Id == "threat").Value);
            seq = pending.Seq;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var resumed = new TableSession(restarted, heroId);
        await using var officerAgain = new TableSession(restarted, officerId);
        await resumed.Connect(room, "斥候", token);
        await officerAgain.Connect(room, "守卫", token);
        var pendingAgain = await resumed.View(view => view.Seq == seq, token);
        Assert.True(pendingAgain.StatusStarting);
        Assert.Equal("activation", pendingAgain.Phase);
        var finished = await resumed.Apply(Choose(pendingAgain, response), token);
        Assert.Null(finished.Action.Choice);
        Assert.False(finished.StatusStarting);
        Assert.Equal("status", finished.Phase);
        var officerView = await officerAgain.View(view => view.Seq == finished.Seq && view.Action.Choice is null, token);
        Assert.Equal(gained, officerView.Trackers.Single(tracker => tracker.Id == "threat").Value);
        await officerAgain.Apply(new { type = "round.statusDone" }, token);
        var nextStatus = await resumed.Apply(new { type = "round.end" }, token);
        Assert.True(nextStatus.StatusStarting);
        var undone = await resumed.Apply(new { type = "undo" }, token);
        Assert.False(undone.StatusStarting);
        Assert.Equal("activation", undone.Phase);
        nextStatus = await resumed.Apply(new { type = "round.end" }, token);
        var nextFinished = await resumed.Apply(Choose(nextStatus, "@skip"), token);
        officerView = await officerAgain.View(view => view.Seq == nextFinished.Seq && view.Action.Choice is null, token);
        Assert.Equal(gained + 3, officerView.Trackers.Single(tracker => tracker.Id == "threat").Value);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task EffectTestExposesSuccessCountToEitherBranch(bool usesDice, int successes)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("training", "unit", Unit, RuleTiming.ActivationStart, """
            {
              "type": "test", "attribute": "strength", "target": {"kind":"self"},
              "difficulty": 2, "storeAs": "successes",
              "onSuccess": [{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"successes"}}],
              "onFailure": [{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"successes","multiplier":2}}]
            }
            """);
        var extraDie = Effect("extra-test-die", "unit", Unit, RuleTiming.TestBeforeRoll,
            """{"type":"addDie","pool":"test","die":"training-bonus","count":1}""");
        var room = TestRoom(package with
        {
            Effects = [effect, extraDie],
            Dice = [.. package.Dice, new("training", "检定骰", "#555555", "attack", [new(0, successes, 0, 0, 0, 0, null)]),
                new("training-bonus", "追加检定骰", "#777777", "attack", [new(0, 0, 0, 0, 0, 0, null)])],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with
            {
                Attributes = usesDice ? new() { ["strength"] = ["training"] } : null,
                FixedAttributeSuccesses = usesDice ? null : successes
            } : unit).ToArray()
        });
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        room.Board.Activation = new(actor.GroupId, "p1", actor.Id, 2, []);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("training"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));

        rules.Drain();

        Assert.Equal(2, Assert.Single(room.Board.Trackers).Value);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(successes, roll.Test!.Total);
        Assert.Equal(usesDice ? null : successes, roll.Test.AutomaticSuccesses);
        Assert.Equal(usesDice ? 2 : 1, roll.Dice.Length);
    }

    [Theory]
    [InlineData(2, "pay", 4, 2, 0)]
    [InlineData(2, "@skip", 2, 1, 0)]
    [InlineData(3, null, 3, 1, 0)]
    [InlineData(2, "pay", 4, 1, -1)]
    [InlineData(2, "@skip", 2, 0, -1)]
    [InlineData(3, null, 3, 0, -2)]
    public async Task EffectTestOffersTheTesterAnAffordableStrainBonusBeforeRolling(int strain,
        string? selection, int expectedStrain, int successes, int modifier)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("training", "unit", Unit, RuleTiming.ActivationStart, $$$"""
            {"type":"test","attribute":"strength","target":{"kind":"enemy"},"difficulty":2,
             "successModifier":{{{modifier}}},"strainBonus":{"cost":2,"successes":1}}
            """);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Dice = [.. package.Dice, new("training", "检定骰", "#555555", "attack", [new(0, 1, 0, 0, 0, 0, null)])],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with
            {
                Strain = 4,
                Attributes = new() { ["strength"] = ["training"] }
            } : unit).ToArray()
        }) with { Mode = "campaign" };
        var source = NoticeFigure("trainer", "trainers", "p1", Unit, 1, 1);
        var tester = NoticeFigure("tester", "testers", "p2", Enemy, 2, 1) with { Strain = strain };
        room.Board.Figures.AddRange([source, tester]);
        room.Board.Activation = new(source.GroupId, source.Owner, source.Id, 2, []);
        var batch = new RuleBatch("training");
        var rules = new RuleBatchContext(room, room.Board, source.Owner, null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, source.Id, new(source.Owner, source.Id));

        rules.Drain();

        if (selection is not null)
        {
            Assert.Equal(tester.Owner, Assert.IsType<PendingChoice>(batch.Choice).Seat);
            Assert.Empty(room.Board.Rolls);
            Assert.Equal(strain, room.Board.Figures.Single(figure => figure.Id == tester.Id).Strain);
            rules.Resolve(selection);
            rules.Drain();
        }

        Assert.Null(batch.Choice);
        Assert.Equal(expectedStrain, room.Board.Figures.Single(figure => figure.Id == tester.Id).Strain);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.True(roll.Applied);
        Assert.Null(roll.TargetAudience);
        Assert.Equal(successes, roll.Test!.Total);
        Assert.Equal(1, roll.Test.Rolled);
        Assert.Equal(modifier + (selection == "pay" ? 1 : 0), roll.Test.SuccessModifier);
        Assert.Equal(successes == 2, roll.Test.Passed);
    }

    [Theory]
    [InlineData(0, "@skip", 0, 0, 2)]
    [InlineData(0, "1", 1, 1, 2)]
    [InlineData(0, "2", 2, 2, 2)]
    [InlineData(3, "1", 4, 1, 1)]
    [InlineData(4, null, 4, 0, 0)]
    public async Task EffectTestOffersSelectableStrainBeforeCreatingRoll(int strain, string? selection,
        int expectedStrain, int expectedBonus, int affordableCosts)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("training", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"test","attribute":"strength","target":{"kind":"enemy"},"difficulty":2,
             "strainBonus":{"maxCost":2,"successesPerCost":1}}
            """);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Dice = [.. package.Dice, new("training", "检定骰", "#555555", "attack", [new(0, 1, 0, 0, 0, 0, null)])],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with
            {
                Strain = 4,
                Attributes = new() { ["strength"] = ["training"] }
            } : unit).ToArray()
        }) with { Mode = "campaign" };
        var source = NoticeFigure("trainer", "trainers", "p1", Unit, 1, 1);
        var tester = NoticeFigure("tester", "testers", "p2", Enemy, 2, 1) with { Strain = strain };
        room.Board.Figures.AddRange([source, tester]);
        room.Board.Activation = new(source.GroupId, source.Owner, source.Id, 2, []);
        var batch = new RuleBatch("training");
        var rules = new RuleBatchContext(room, room.Board, source.Owner, null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, source.Id, new(source.Owner, source.Id));

        rules.Drain();

        if (affordableCosts > 0)
        {
            Assert.Equal(tester.Owner, Assert.IsType<PendingChoice>(batch.Choice).Seat);
            Assert.Equal(Enumerable.Range(1, affordableCosts).Select(cost => cost.ToString()).Append("@skip"),
                batch.Choice!.Options!.Select(option => option.Id));
            Assert.Empty(room.Board.Rolls);
            Assert.Equal(strain, room.Board.Figures.Single(figure => figure.Id == tester.Id).Strain);
            rules.Resolve(selection!);
            rules.Drain();
        }
        else
            Assert.Null(batch.Choice);

        Assert.Null(batch.Choice);
        Assert.Equal(expectedStrain, room.Board.Figures.Single(figure => figure.Id == tester.Id).Strain);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1 + expectedBonus, roll.Test!.Total);
        Assert.Equal(expectedBonus, roll.Test.SuccessModifier);
        Assert.Equal(expectedBonus > 0, roll.Test.Passed);
    }

    [Fact]
    public async Task EffectTestUsesFocusAppliedDuringThePreRollWindow()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var test = Effect("test-skill", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"test","attribute":"strength","target":{"kind":"self"},"difficulty":2}""");
        var focus = Effect("focus-check", "unit", Unit, RuleTiming.TestBeforeRoll,
            """{"type":"applyCondition","conditionId":"focus","target":{"kind":"self"}}""");
        var die = new DieDef("training", "检定骰", "#555555", "attack", [new(0, 1, 0, 0, 0, 0, null)]);
        var room = TestRoom(package with
        {
            Effects = [test, focus],
            Conditions = [new("focus", "专注", "")],
            Dice = [die, die with { Id = "green" }],
            Units = package.Units.Select(unit => unit.Id == Unit
                ? unit with { Attributes = new() { ["strength"] = [die.Id] }, FixedAttributeSuccesses = null }
                : unit).ToArray()
        });
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("training"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));

        rules.Drain();

        var roll = Assert.Single(room.Board.Rolls);
        Assert.Equal(new[] { die.Id, "green" }, roll.Dice.Select(item => item.DieId));
        Assert.True(roll.Test!.Passed);
        Assert.Empty(Assert.Single(room.Board.Figures).Conditions);
    }

    [Fact]
    public async Task EffectTestResumesSelectedRerollAndUsesModifiedResultAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        TableView choosing;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var training = Effect("training", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"test","attribute":"strength","target":{"kind":"self"},
                 "difficulty":2,"storeAs":"total","onSuccess":[
                    {"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"total"}}]}
                """);
            var reroll = Effect("try-again", "unit", Unit, RuleTiming.TestRoll,
                """{"type":"rerollDie","pool":"test","count":1,"choose":"required"}""") with { Mode = "activated" };
            var result = Effect("add-successes", "unit", Unit, RuleTiming.TestResolve,
                """{"type":"modifyRoll","roll":"current","field":"successes","delta":2}""") with
            {
                Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                    """{"type":"compare","ref":"test.attribute","operator":"eq","value":"strength"}""", Database.Json)
            };
            room = await Create(http, token, [training, reroll, result, Reward("after-test", "unit", Unit, "p1", "检定后记一分")],
                package => package with
                {
                    Dice = [.. package.Dice, new("training", "检定骰", "#555555", "attack",
                        Enumerable.Repeat(new DieFace(0, 0, 0, 0, 0, 0, null), 6).ToArray())],
                    Units = package.Units.Select(unit => unit.Id == Unit
                        ? unit with { Attributes = new() { ["strength"] = ["training", "training"] }, FixedAttributeSuccesses = null }
                        : unit).ToArray()
                });
            await using var red = new TableSession(app, playerId);
            await using var blue = new TableSession(app);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var group = await Place(red, "p1", 1, 1, token);
            var offer = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
            Assert.Contains(offer.Action.Choice!.Options!, option => option.Id == "activate");
            choosing = await red.Apply(Choose(offer, "activate"), token);

            var roll = Assert.Single(choosing.Rolls);
            Assert.Equal(roll.Id, choosing.Action.Choice!.RollId);
            Assert.Equal(new[] { "0", "1" }, choosing.Action.Choice.Options!.Select(option => option.Id));
            Assert.Null(roll.Seed);
            Assert.False(roll.Applied);
            Assert.Equal(0, choosing.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
            Assert.Empty((await blue.View(view => view.Seq == choosing.Seq, token)).Rolls);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var pending = await restored.Connect(room, "红方", token);
        Assert.Equal(choosing.Action.Choice!.Id, pending.Action.Choice!.Id);
        var complete = await restored.Apply(Choose(pending, "1"), token);
        Assert.Null(complete.Action.Choice);
        var completed = Assert.Single(complete.Rolls);
        Assert.True(completed.Applied);
        Assert.Null(completed.Seed);
        Assert.False(completed.Dice[0].Rerolled);
        Assert.True(completed.Dice[1].Rerolled);
        Assert.Equal(2, completed.Test!.SuccessModifier);
        Assert.Equal(2, completed.Test.Total);
        Assert.True(completed.Test.Passed);
        Assert.Equal(3, complete.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Null(undone.Activation);
        Assert.Equal(0, undone.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task OpposingEffectTestShowsItsDiceToTheTesterAndOffersTheirReroll()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var training = Effect("training", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"test","attribute":"strength","target":{"kind":"enemy"},"difficulty":1}""") with { Visibility = "owner" };
        var reroll = Effect("try-again", "card", "p2-card-01", RuleTiming.TestRoll,
            """{"type":"rerollDie","pool":"test","count":1,"choose":"optional"}""") with { Mode = "activated" };
        var room = TestRoom(package with
        {
            Effects = [training, reroll],
            Dice = [.. package.Dice, new("training", "检定骰", "#555555", "attack", [new(0, 0, 0, 0, 0, 0, null)])],
            Units = package.Units.Select(unit => unit.Id == Enemy
                ? unit with { Attributes = new() { ["strength"] = ["training"] }, FixedAttributeSuccesses = null } : unit).ToArray()
        });
        var source = NoticeFigure("trainer", "trainers", "p1", Unit, 1, 1);
        room.Board.Figures.AddRange([source, NoticeFigure("tester", "testers", "p2", Enemy, 2, 1)]);
        room.Board.Zones.Add(new("p2-play", "p2", "play", "场上", "all", [new("kit", "p2-card-01", true, false)]));
        var batch = new RuleBatch("training");
        var rules = new RuleBatchContext(room, room.Board, source.Owner, null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, source.Id, new(source.Owner, source.Id));

        rules.Drain();

        Assert.Equal("p2", Assert.IsType<PendingChoice>(batch.Choice).Seat);
        Assert.True(StoryVisibility.CanSeeRoll(room.Board, Assert.Single(room.Board.Rolls), "p2"));
    }

    [Theory]
    [InlineData(4, "patrol", "all", true)]
    [InlineData(5, "patrol", "all", false)]
    [InlineData(4, "other", "all", false)]
    [InlineData(4, "patrol", "p1", false)]
    public async Task EffectRollOffersCardResponseOnlyForVisibleRollerInScope(int x, string faction,
        string visibility, bool offered)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var roll = Effect("practice-roll", "unit", Unit, RuleTiming.ActivationStart,
            $$"""{"type":"roll","roller":"source.figure","dice":["aim"],"storeAs":"result","visibility":"{{visibility}}"}""");
        var answer = Effect("practice-reroll", "card", "p2-card-01", RuleTiming.DiceRoll,
            """{"type":"rerollDie","pool":"free","count":1,"choose":"optional"}""") with
        {
            Mode = "activated", Cost = new() { Exhaust = true },
            Source = new("card", "p2-card-01")
            {
                RollScope = new("range") { ObjectKind = "figure", Range = 3, Faction = "patrol", Anchor = "source.figure" }
            }
        };
        package = package with
        {
            Effects = [roll, answer],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Faction = faction } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var roller = NoticeFigure("roller", "roller-group", "p1", Unit, x, 1);
        var holder = NoticeFigure("holder", "holder-group", "p2", Enemy, 1, 1);
        room.Board.Figures.AddRange([roller, holder]);
        room.Board.Groups.AddRange([
            new(roller.GroupId, "p1", Unit, "演习组", false, [roller.Id]),
            new(holder.GroupId, "p2", Enemy, "支援组", false, [holder.Id]) { HeroId = "holder" }
        ]);
        room.Board.Zones.Add(new("p2-hero-holder", "p2", "play", "演习牌区", "all",
            [new("support", "p2-card-01", true, false)]));
        var batch = new RuleBatch("practice-roll");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "practice", new("p1", roller.Id));
        rules.Drain();

        var result = Assert.Single(room.Board.Rolls);
        Assert.Equal(roller.Id, result.AttackerFigureId);
        if (offered)
        {
            Assert.Equal("p2", batch.Choice?.Seat);
            Assert.Null(result.Seed);
            rules.Resolve("activate");
            rules.Drain();
            Assert.Equal("p1", batch.Choice?.Seat);
            Assert.True(Assert.Single(room.Board.Zones.Single(zone => zone.Id == "p2-hero-holder").Cards).Exhausted);
            rules.Resolve("0");
            rules.Drain();
            Assert.True(Assert.Single(Assert.Single(room.Board.Rolls).Dice).Rerolled);
        }
        else
        {
            Assert.True(result.Applied);
            Assert.False(Assert.Single(result.Dice).Rerolled);
        }
        // 等响应和重掷都结束才记一条。
        Assert.Single(rules.Logs, entry => entry.Type == "effect.roll");
        Assert.Null(batch.Choice);
    }

    [Fact]
    public async Task EffectRollUsesFinalDiceAfterCrossSeatChoiceAndRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var rollerPlayer = Guid.NewGuid().ToString();
        var supportPlayer = Guid.NewGuid().ToString();
        string roomId, cardId, choiceId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var roll = Effect("practice-roll", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"roll","roller":"source.figure","dice":["aim","aim"],"storeAs":"result","visibility":"all"}
                """, """{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"result.damage"}}""");
            var reroll = Effect("practice-reroll", "card", "p2-card-01", RuleTiming.DiceRoll,
                """{"type":"rerollDie","pool":"free","count":{"ref":"roll.rerollable"},"choose":"optional"}""") with
            {
                Mode = "activated", Cost = new() { Exhaust = true },
                Source = new("card", "p2-card-01") { RollScope = new("enemy") }
            };
            var second = Effect("practice-follow-up", "unit", Enemy, RuleTiming.DiceRoll,
                """{"type":"rerollDie","pool":"free","count":1,"choose":"optional"}""") with
            {
                Mode = "activated",
                Source = new("unit", Enemy) { RollScope = new("enemy") }
            };
            roomId = await Create(http, token, [roll, reroll, second]);
            await using var red = new TableSession(app, rollerPlayer);
            await using var blue = new TableSession(app, supportPlayer);
            await red.Join(roomId, "巡逻队", "p1", token);
            await blue.Join(roomId, "支援队", "p2", token);
            var group = await Place(red, "p1", 1, 1, token);
            await Place(blue, "p2", 2, 1, token);
            var setup = await blue.Apply(new { type = "card.add", defId = "p2-card-01", zoneId = "p2-play" }, token);
            cardId = Assert.Single(setup.Zones.Single(zone => zone.Id == "p2-play").Cards).Id;

            var first = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
            var offer = await blue.View(view => view.Seq == first.Seq, token);
            Assert.Equal(new[] { "activate", "@skip" }, offer.Action.Choice!.Options!.Select(option => option.Id));
            var waiting = await blue.Apply(Choose(offer, "activate"), token);
            Assert.Null(waiting.Action.Choice!.Options);
            var picking = await red.View(view => view.Seq == waiting.Seq, token);
            Assert.Equal(new[] { "0", "1", "@skip" }, picking.Action.Choice!.Options!.Select(option => option.Id));
            Assert.Equal(Assert.Single(picking.Rolls).Id, picking.Action.Choice.RollId);
            Assert.Null(Assert.Single(picking.Rolls).Seed);
            var partial = await red.Apply(Choose(picking, "1"), token);
            choiceId = partial.Action.Choice!.Id!;
            Assert.Equal(new[] { "0", "@skip" }, partial.Action.Choice.Options!.Select(option => option.Id));
            Assert.Equal(0, partial.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, rollerPlayer);
        await using var support = new TableSession(restarted, supportPlayer);
        var pending = await restored.Connect(roomId, "巡逻队", token);
        await support.Connect(roomId, "支援队", token);
        Assert.Equal(choiceId, pending.Action.Choice!.Id);
        var afterReroll = await restored.Do(Choose(pending, "@skip"), token);
        Assert.True(afterReroll.Ok, afterReroll.Error);
        var nextOffer = await support.View(view => view.Seq == afterReroll.Seq
            && view.Action.Choice?.Options?.Any(option => option.Id == "activate") == true, token);
        var nextWaiting = await support.Do(Choose(nextOffer, "activate"), token);
        Assert.True(nextWaiting.Ok, nextWaiting.Error);
        // 待选续跑沿用同一 seq，重连推送仍可能包含上一份待选。
        var nextPick = await restored.View(view => view.Seq == nextWaiting.Seq
            && view.Action.Choice?.Id is { } id && id != choiceId, token);
        Assert.Equal(new[] { "0", "@skip" }, nextPick.Action.Choice!.Options!.Select(option => option.Id));
        var complete = await restored.Apply(Choose(nextPick, "@skip"), token);
        Assert.Null(complete.Action.Choice);
        var result = Assert.Single(complete.Rolls);
        Assert.True(result.Applied);
        Assert.Null(result.Seed);
        Assert.False(result.Dice[0].Rerolled);
        Assert.True(result.Dice[1].Rerolled);
        using var packageClient = restarted.CreateClient();
        var package = (await packageClient.GetFromJsonAsync<PackageDef>("/api/packages/effect-test", token))!;
        var faces = package.Dice.Single(die => die.Id == "aim").Faces;
        Assert.Equal(result.Dice.Sum(die => faces[die.Face].Damage),
            complete.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Null(undone.Activation);
        Assert.Equal(0, undone.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.False(undone.Zones.SelectMany(zone => zone.Cards).Single(card => card.Id == cardId).Exhausted);
    }

    [Fact]
    public async Task RerollSelectionForAnotherFiguresTestBelongsToTheTester()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var tester = NoticeFigure("tester", "tester-group", "p1", Unit, 1, 1);
        var sourceFigure = NoticeFigure("source", "source-group", "p2", Enemy, 2, 1);
        room.Board.Figures.AddRange([tester, sourceFigure]);
        var rollId = "test-roll";
        room.Board.Rolls.Add(new(rollId, 1, "p1", "test", "strength", tester.Id, null, null,
            [new(package.Dice[0].Id, "test", 0)], new(0, 0, 0, 0, 0, 0, 0, []), null, false));

        var reroll = Effect("reroll-test", "unit", Enemy, RuleTiming.TestRoll,
            """{"type":"rerollDie","pool":"test","count":1,"choose":"required"}""") with
        {
            Mode = "triggered"
        };
        var source = new ActiveEffect("reroll-instance", RuleHookScope.P2, 0, reroll,
            "支援效果", "p2", sourceFigure.Id);
        var trigger = new RuleTrigger(RuleTiming.TestRoll, rollId, null, "p2");
        var window = new EffectWindow(Seat: "p2", FigureId: tester.Id, AttackId: rollId,
            TestSeed: new string('0', 64));
        var state = new EffectContinuation(source, trigger, window);
        state.Steps.Add(new(reroll.Operations[0], null));
        var batch = new RuleBatch("reroll-test");
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);

        new EffectExecution(rules, state).Continue();

        Assert.Equal("p1", batch.Choice!.Seat);
        Assert.Equal("0", Assert.Single(batch.Choice.Options).Id);
    }

    [Fact]
    public async Task NumericEffectArgumentsCanCalculateFromMultipleContextReferences()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("calculated-reward", "unit", Unit, RuleTiming.ActivationStart, """
            {
              "type":"test", "attribute":"strength", "target":{"kind":"self"},
              "difficulty":1, "storeAs":"successes",
              "onSuccess":[{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{
                "subtract":[{"ref":"threat-level"},{"ref":"successes"}]
              }}]
            }
            """);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { FixedAttributeSuccesses = 1 } : unit).ToArray()
        });
        PackageValidation.Validate(room.Package);
        room.Board.Trackers.Add(new("threat-level", "威胁等级", "p1", 5));
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        room.Board.Activation = new(actor.GroupId, "p1", actor.Id, 2, []);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("calculated-reward"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));

        rules.Drain();

        Assert.Equal(4, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task NumericEffectArgumentsReadStrainFromAChosenNeighbor(int strain)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("copy-strain", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"sequence","operations":[
                {"type":"choose","choiceId":"recipient","prompt":"选择承受疲劳的英雄","required":true,
                 "source":{"kind":"playerChoice","objectKind":"hero"}},
                {"type":"choose","choiceId":"neighbor","prompt":"选择相邻英雄","required":true,
                 "source":{"kind":"adjacent","anchor":"choice.recipient","objectKind":"hero",
                           "excludeRef":"choice.recipient"}},
                {"type":"strain","target":{"kind":"context","selector":"choice.recipient"},
                 "amount":{"ref":"figure.strain.choice.neighbor"}}
            ]}
            """);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 5 } : unit).ToArray()
        }) with { Mode = "campaign" };
        PackageValidation.Validate(room.Package);
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        var recipient = NoticeFigure("recipient", "recipient-group", "p2", Enemy, 2, 1) with { Strain = 1 };
        var neighbor = NoticeFigure("neighbor", "neighbor-group", "p2", Enemy, 2, 2) with { Strain = strain };
        var distant = NoticeFigure("distant", "distant-group", "p2", Enemy, 5, 1) with { Strain = 4 };
        room.Board.Figures.AddRange([actor, recipient, neighbor, distant]);

        var batch = new RuleBatch("copy-strain");
        var hooks = new RuleHooks();
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));
        rules.Drain();
        Assert.Contains(Assert.IsType<PendingChoice>(batch.Choice).Options, option => option.Id == recipient.Id);
        rules.Resolve(recipient.Id);
        rules.Drain();
        Assert.Equal(neighbor.Id, Assert.Single(Assert.IsType<PendingChoice>(batch.Choice).Options).Id);

        var saved = JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json);
        var resumed = JsonSerializer.Deserialize<RuleBatch>(saved, Database.Json)!;
        rules = new(room, room.Board, "p1", null, hooks, resumed);
        rules.Resolve(neighbor.Id);
        rules.Drain();

        Assert.Equal(1 + strain, FigureDamage.RequireFigure(room.Board, recipient.Id).Strain);
        Assert.Equal(strain, FigureDamage.RequireFigure(room.Board, neighbor.Id).Strain);
    }

    [Fact]
    public async Task NumericEffectArgumentsCanCapAContextValue()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("capped-reward", "unit", Unit, RuleTiming.ActivationStart, """
            {
              "type":"resource", "resourceId":"vp-p1", "target":"p1",
              "delta":{"min":[{"ref":"threat-level"},3]}
            }
            """);
        var room = TestRoom(package with { Effects = [effect] });
        PackageValidation.Validate(room.Package);
        room.Board.Trackers.Add(new("threat-level", "威胁等级", "p1", 5));
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        room.Board.Activation = new(actor.GroupId, "p1", actor.Id, 2, []);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("capped-reward"));

        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));
        rules.Drain();

        Assert.Equal(3, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task CompletedActionsAreRecordedWithTheirActivationAndTarget()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var figure = NoticeFigure("figure", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(figure);
        var active = new ActivationView("group", "p1", figure.Id, 2, []) { Id = "activation-1" };
        room.Board.Activation = active;
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("history"));
        var input = new OperationInput(JsonSerializer.SerializeToElement(new { }, Database.Json));

        ActionEngine.CompleteAction(rules, "action.move", input, active);

        var action = Assert.Single(room.Board.Effects.ActionHistory);
        Assert.Equal("activation-1", action.ActivationId);
        Assert.Equal(figure.Id, action.TargetId);
        Assert.Equal("move", action.Kind);
    }

    [Fact]
    public async Task AbilityReferenceRepeatsForFreeWithAnOverriddenTargetRange()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var calledAbility = Effect("called-ability", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"modifyStat","stat":"speed","delta":1,"duration":{"type":"round"}}""") with
        {
            Mode = "activated",
            Cost = new("vp-p1", 1),
            Target = new("range")
            {
                Anchor = "source.figure", Range = 3, Relation = "ally", ObjectKind = "figure", IncludeSelf = false
            }
        };
        var parent = Effect("caller", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"resolveAbility","effectId":"called-ability","times":2,"range":1}""");
        var room = TestRoom(package with { Effects = [parent, calledAbility] });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1),
            NoticeFigure("near", "near-group", "p1", Unit, 2, 1),
            NoticeFigure("far", "far-group", "p1", Unit, 4, 1)
        ]);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("ability-reference"));
        var trigger = new RuleTrigger(RuleTiming.ActivationStart, "activation", null, "p1");
        var source = new ActiveEffect(parent.Id, RuleHookScope.Mission, 0, parent, "演习效果", "p1", "actor");
        var state = new EffectContinuation(source, trigger, new("p1", FigureId: "actor", Values: []));
        state.Steps.Add(new(parent.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.Equal(2, room.Board.Effects.Stats.Count(stat => stat.FigureId == "near"));
        Assert.DoesNotContain(room.Board.Effects.Stats, stat => stat.FigureId == "far");
        Assert.Equal(0, room.Board.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task AbilityReferenceActivationLimitCapsUsesAndResetsWithTheNextActivation()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var calledAbility = Effect("called-ability", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var caller = Effect("caller", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"resolveAbility","effectId":"called-ability","perActivation":2}""",
            """{"type":"resolveAbility","effectId":"called-ability","perActivation":2}""",
            """{"type":"resolveAbility","effectId":"called-ability","perActivation":2}""");
        var room = TestRoom(package with { Effects = [caller, calledAbility] });
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("ability-limit"));

        RunActivation("activation-one");
        RunActivation("activation-two");

        Assert.Equal(4, room.Board.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        var useId = EffectRuntime.InstanceId(package.Id, calledAbility.Id, actor.Id);
        Assert.Equal(2, room.Board.Effects.Uses.Count(use => use.EffectId == useId
            && use.Activation == "activation-one"));
        Assert.Equal(2, room.Board.Effects.Uses.Count(use => use.EffectId == useId
            && use.Activation == "activation-two"));

        void RunActivation(string activationId)
        {
            room.Board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 2, []) { Id = activationId };
            var trigger = new RuleTrigger(RuleTiming.ActivationStart, activationId, null, actor.Owner);
            var source = new ActiveEffect(caller.Id, RuleHookScope.Mission, 0, caller, "演习效果", actor.Owner, actor.Id);
            var state = new EffectContinuation(source, trigger,
                new(actor.Owner, FigureId: actor.Id, Values: []));
            state.Steps.AddRange(caller.Operations.Select(operation => new EffectStep(operation, actor.Id)));
            new EffectExecution(rules, state).Continue();
        }
    }

    [Fact]
    public async Task RoundChoiceIsConsumedByTheFirstMatchingActivation()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("round-selection", "scenario", "supplies", RuleTiming.RoundStart, """
            {"type":"choose","choiceId":"selected","source":{"kind":"playerChoice","objectKind":"figure",
             "relation":"ally","includeSelf":true},"required":true,"remember":"round","prompt":"选择演习棋子"}
            """, """
            {"type":"if","condition":{"type":"compare","ref":"activation.figure","operator":"eq",
             "value":{"ref":"choice.selected"}},"then":[
               {"type":"resource","target":"p1","resourceId":"vp-p1","delta":1},
               {"type":"consumeChoice","choiceId":"selected"}]}
            """) with { Timing = [RuleTiming.RoundStart, RuleTiming.ActivationStart] };
        var room = TestRoom(package with { Effects = [effect] });
        var chosen = NoticeFigure("chosen", "chosen-group", "p1", Unit, 1, 1);
        var other = NoticeFigure("other", "other-group", "p1", Unit, 2, 1);
        room.Board.Figures.AddRange([chosen, other]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.Mission, 0, effect, "演习效果", "p1", null);
        var hooks = new RuleHooks();
        var roundBatch = new RuleBatch("round-choice");
        var roundRules = new RuleBatchContext(room, room.Board, "p1", null, hooks, roundBatch);
        var roundState = new EffectContinuation(source,
            new(RuleTiming.RoundStart, "round-start:1", null, "p1"),
            new("p1", Values: EffectRuntime.Fields()));
        roundState.Steps.AddRange(effect.Operations.Select(operation => new EffectStep(operation, null)));

        new EffectExecution(roundRules, roundState).Continue();

        Assert.Equal([chosen.Id, other.Id], roundBatch.Choice!.Options!.Select(option => option.Id));
        var savedBatch = JsonSerializer.Deserialize<RuleBatch>(
            JsonSerializer.SerializeToUtf8Bytes(roundBatch, Database.Json), Database.Json)!;
        roundRules = new(room, room.Board, "p1", null, hooks, savedBatch);
        roundRules.Resolve(chosen.Id);
        roundRules.Drain();
        Assert.Equal(chosen.Id, Assert.Single(room.Board.Effects.Choices).Value);
        Assert.True(room.Board.Effects.Choices[0].PersistForRound);

        (RuleBatch Batch, EffectContinuation State) StartActivation(FigureView figure, string activationId)
        {
            room.Board.Activation = new(figure.GroupId, "p1", figure.Id, 2, []) { Id = activationId };
            var batch = new RuleBatch(activationId);
            var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
            var state = new EffectContinuation(source,
                new(RuleTiming.ActivationStart, activationId, null, "p1"),
                new("p1", FigureId: figure.Id, Values: EffectRuntime.Fields(("activation.figure", figure.Id))));
            state.Steps.AddRange(effect.Operations.Select(operation => new EffectStep(operation, null)));
            new EffectExecution(rules, state).Continue();
            rules.Drain();
            return (batch, state);
        }

        var otherActivation = StartActivation(other, "activation-other");
        Assert.Equal(0, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Single(room.Board.Effects.Choices);

        var chosenActivation = StartActivation(chosen, "activation-chosen");
        Assert.Equal(chosen.Id, chosenActivation.State.Values["choice.selected"].GetString());
        Assert.True(new EffectExecution(new(room, room.Board, "p1", null, hooks, chosenActivation.Batch),
            chosenActivation.State).Matches(effect.Operations[1].Arguments!["condition"].Deserialize<ConditionExpr>(Database.Json)));
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Empty(room.Board.Effects.Choices);

        var repeated = StartActivation(chosen, "activation-again");
        Assert.Null(repeated.Batch.Choice);
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Empty(room.Board.Effects.Choices);
    }

    [Fact]
    public async Task RepeatedAbilityNotifiesSupportTwiceWithoutCallingItselfAgain()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var signal = Effect("signal", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with { Completion = new() };
        var repeat = Effect("repeat", "unit", Unit, RuleTiming.EffectAfter,
            """{"type":"resolveAbility","effectId":"signal"}""");
        var support = Effect("support", "unit", Unit, RuleTiming.EffectAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":3}""");
        var room = TestRoom(package with { Effects = [signal, repeat, support] });
        room.Board.Figures.Add(NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1));
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("repeat"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "start", new(FigureId: "actor"));
        rules.Drain();
        Assert.Equal(8, room.Board.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("near")]
    [InlineData("far")]
    [InlineData("@skip")]
    [InlineData("near", true)]
    [InlineData("far", true)]
    public async Task AbilityCompletionUsesTheActualChoiceAfterResuming(string selected, bool borrowed = false)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var command = Effect("signal", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"choose","choiceId":"ally","required":false,"prompt":"选择友方棋子",
             "source":{"kind":"ally","objectKind":"figure"}}
            """) with { Completion = new("choice.ally") };
        var response = Effect("follow-signal", "unit", Unit, RuleTiming.EffectAfter, """
            {"type":"modifyStat","stat":"speed","delta":1,"duration":{"type":"round"},
             "target":{"kind":"context","selector":"effect.target"}}
            """) with
        {
            Conditions = new("compare") { Ref = "effect.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(command.Id) }
        };
        var caller = Effect("relay", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"resolveAbility","effectId":"signal"}""");
        var room = TestRoom(package with { Effects = borrowed
            ? [caller, command with { Timing = [RuleTiming.EffectActivate], Mode = "activated" }, response]
            : [command, response] });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1),
            NoticeFigure("near", "near-group", "p1", Enemy, 2, 1),
            NoticeFigure("far", "far-group", "p1", Enemy, 4, 1)
        ]);
        var hooks = new RuleHooks();
        var batch = new RuleBatch("completion");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "signal", new(FigureId: "actor"));
        rules.Drain();
        Assert.Contains(Assert.IsType<PendingChoice>(batch.Choice).Options, option => option.Id == selected);
        Assert.Empty(room.Board.Effects.Stats);

        var saved = JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json);
        var resumed = JsonSerializer.Deserialize<RuleBatch>(saved, Database.Json)!;
        rules = new(room, room.Board, "p1", null, hooks, resumed);
        rules.Resolve(selected);
        rules.Drain();

        if (selected == "@skip")
            Assert.Empty(room.Board.Effects.Stats);
        else
            Assert.Equal(selected, Assert.Single(room.Board.Effects.Stats).FigureId);
    }

    [Fact]
    public async Task AbilityCompletionCanRecordFlagForTheSameAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("guard", "unit", Enemy, RuleTiming.AttackDeclare,
                """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""") with
            {
                Completion = new()
            },
            Effect("record-guard", "unit", Enemy, RuleTiming.EffectAfter,
                """{"type":"recordAttackFlag","key":"guard"}""") with
            {
                Conditions = new("compare") { Ref = "effect.id", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("guard") }
            },
            Effect("reward-guard", "unit", Enemy, RuleTiming.AttackAfter,
                """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""") with
            {
                Conditions = new("compare") { Ref = "attack.flag.guard", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(true) }
            }
        ], package => NestedAttackPackage(package));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var target = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var finished = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] }
        }, token);

        Assert.Null(finished.Action.Choice);
        Assert.True(Assert.Single(finished.Rolls).Applied);
        Assert.Equal(1, finished.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);
    }

    [Fact]
    public async Task ActionHistoryConditionsMatchFigureGroupAndSeatScopes()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var figure = NoticeFigure("figure", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(figure);
        room.Board.Activation = new("group", "p1", figure.Id, 1, []) { Id = "activation-1" };
        room.Board.Effects.ActionHistory.Add(new(room.Board.Round, "activation-1", "p1", "group", figure.Id, "move", figure.Id));
        room.Board.Effects.Activations.Add(new(room.Board.Round, "activation-1", "p1", "group", figure.Id));
        var context = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("history"));

        foreach (var scope in new[] { "figure", "group", "seat" })
        {
            var effect = Effect("history-" + scope, "unit", Unit, RuleTiming.AfterAction,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
            {
                Conditions = new("actionHistory") { Scope = scope, Action = "move", TargetRef = "source.figure" }
            };
            var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", figure.Id);
            var trigger = new RuleTrigger(RuleTiming.AfterAction, "action", null);
            var state = new EffectContinuation(source, trigger, new(Values: []));
            Assert.True(new EffectExecution(context, state).Matches(effect.Conditions));
        }

        var wrongTarget = Effect("wrong-target", "unit", Unit, RuleTiming.AfterAction,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("actionHistory") { Scope = "figure", Action = "move", TargetRef = "another-figure" }
        };
        var mismatchedState = new EffectContinuation(
            new(wrongTarget.Id, RuleHookScope.P1, 0, wrongTarget, "演习效果", "p1", figure.Id),
            new(RuleTiming.AfterAction, "action", null), new(Values: []));
        Assert.False(new EffectExecution(context, mismatchedState).Matches(wrongTarget.Conditions));

        var firstActivation = Effect("first-activation", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("firstActivation") { Scope = "seat" }
        };
        var firstState = new EffectContinuation(
            new(firstActivation.Id, RuleHookScope.P1, 0, firstActivation, "演习效果", "p1", figure.Id),
            new(RuleTiming.ActivationStart, "activation", null), new(Values: []));
        Assert.True(new EffectExecution(context, firstState).Matches(firstActivation.Conditions));
        room.Board.Effects.Activations.Add(new(room.Board.Round, "activation-2", "p1", "another-group", "another-figure"));
        Assert.False(new EffectExecution(context, firstState).Matches(firstActivation.Conditions));
    }

    [Fact]
    public async Task ExtraMovementCanBeStoredForAnotherFigureAndLoadedAtItsActivation()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("stored-movement", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"extraMovement","target":{"kind":"ally","objectKind":"figure"},"points":3}""");
        var room = TestRoom(package with { Effects = [effect] });
        var recipient = NoticeFigure("recipient", "recipient-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(recipient);

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("movement"));
        rules.Enqueue(RuleTiming.ActivationStart, "movement");
        rules.Drain();

        Assert.Equal(3, room.Board.StoredMovementPoints[recipient.Id]);
        var activation = ActionEngine.StartFigure(room.Board,
            new("recipient-group", "p1", recipient.Id, 2, []), recipient);
        Assert.Equal(recipient.Id, activation.FigureId);
        Assert.Equal(3, room.Board.ActionState.MovementPoints);
        Assert.DoesNotContain(recipient.Id, room.Board.StoredMovementPoints.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttackAfterMovementOutsideActivationResumesTheEffectAndCanBeUndone(bool move)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var counter = Effect("counter", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"extraAttack","attacker":{"kind":"enemy","objectKind":"figure"},"target":{"kind":"self"}}
            """);
        var advance = Effect("advance", "unit", Enemy, RuleTiming.AttackAfter,
            """{"type":"extraMovement","target":{"kind":"self"},"points":1,"immediateOutsideActivation":true}""");
        advance = advance with
        {
            Operations = [.. advance.Operations, JsonSerializer.Deserialize<EffectOp>(
                """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""", Database.Json)!]
        };
        var room = await Create(http, token, [counter, advance], package => NestedAttackPackage(package, redHealth: 20));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var paused = await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var choosing = await blue.View(view => view.Seq == paused.Seq, token);
        Assert.Equal("effect", choosing.Action.Choice?.Kind);
        Assert.True(Assert.Single(choosing.Rolls).Applied);
        Assert.Equal(0, choosing.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);
        Assert.DoesNotContain(choosing.Action.Choice!.Options!, option => option.Id is "cell:1:1" or "cell:4:1");
        Assert.Contains(choosing.Action.Choice.Options!, option => option.Id == "cell:3:1" && option.Cell is { X: 3, Y: 1 });
        Assert.Equal("choiceSeat", (await red.Do(Choose(choosing, "cell:3:1"), token)).Code);

        var complete = await blue.Apply(Choose(choosing, move ? "cell:3:1" : "@skip"), token);
        Assert.Null(complete.Action.Choice);
        Assert.Equal(redGroup.FigureIds[0], complete.Activation!.FigureId);
        Assert.Equal(0, complete.Action.MovementPoints);
        Assert.Equal(move ? 3 : 2, complete.Figures.Single(figure => figure.Id == blueId).X);
        Assert.Equal(1, complete.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(2, undone.Figures.Single(figure => figure.Id == blueId).X);
        Assert.Empty(undone.Rolls);
        Assert.Equal(0, undone.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);
    }

    [Theory]
    [InlineData("campaign", 1)]
    [InlineData("skirmish", 2)]
    public async Task EffectBranchesOnRoomMode(string mode, int points)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("movement", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"if","condition":{"type":"compare","ref":"room.mode","operator":"eq","value":"campaign"},
             "then":[{"type":"extraMovement","target":{"kind":"self"},"points":1}],
             "else":[{"type":"extraMovement","target":{"kind":"self"},"points":2}]}
            """);
        var room = TestRoom(package with { Effects = [effect] }) with { Mode = mode };
        var recipient = NoticeFigure("recipient", "recipient-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(recipient);
        room.Board.Activation = ActionEngine.StartFigure(room.Board, new("recipient-group", "p1", recipient.Id, 2, []), recipient);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("movement"));
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "movement", new(FigureId: recipient.Id));

        rules.Drain();

        Assert.Equal(points, room.Board.ActionState.MovementPoints);
    }

    [Fact]
    public async Task ImmediateExtraMovementStillAddsToTheRecipientsCurrentActivation()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("movement", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"extraMovement","target":{"kind":"self"},"points":2,"immediateOutsideActivation":true}""");
        var room = TestRoom(package with { Effects = [effect] });
        var recipient = NoticeFigure("recipient", "recipient-group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(recipient);
        room.Board.Activation = ActionEngine.StartFigure(room.Board, new("recipient-group", "p1", recipient.Id, 2, []), recipient);

        var batch = new RuleBatch("movement");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        rules.Enqueue(RuleTiming.ActivationStart, "movement");
        rules.Drain();

        Assert.Null(batch.Choice);
        Assert.Equal(2, room.Board.ActionState.MovementPoints);
        Assert.Empty(room.Board.StoredMovementPoints);
    }

    [Fact]
    public async Task PlacementOffersOnlyConstrainedUnoccupiedSpaces()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("placement", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"place","target":{"kind":"ally","objectKind":"figure"},"destination":{"kind":"playerChoice","objectKind":"space","range":2,"anchor":"source.figure"}}""") with
        {
            Target = new("self")
        };
        var room = TestRoom(package with { Effects = [effect] });
        var actor = NoticeFigure("actor", "first-group", "p1", Unit, 1, 1) with { Label = "演习英雄 1" };
        var figure = NoticeFigure("other-hero", "second-group", "p1", Unit, 1, 2) with { Label = "演习英雄 1" };
        room.Board.Figures.AddRange([actor, figure, NoticeFigure("blocker", "other", "p2", Enemy, 2, 1)]);
        room.Board.Groups.AddRange([
            new("first-group", "p1", Unit, "演习英雄", false, [actor.Id]),
            new("second-group", "p1", Unit, "演习英雄", false, [figure.Id])
        ]);
        var batch = new RuleBatch("placement");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", actor.Id);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "placement", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.True(rules.IsPaused);
        Assert.Equal((1, 1), (room.Board.Figures[0].X, room.Board.Figures[0].Y));
        Assert.DoesNotContain(batch.Choice!.Options, option => option.Id == "cell:2:1");
        Assert.Contains(batch.Choice.Options, option => option.Id.StartsWith("cell:", StringComparison.Ordinal));
        Assert.Equal("把演习英雄 1（第 2 组）放到哪格？", batch.Choice.Prompt);

        var areaEffect = Effect("area-practice", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"blast","target":{"kind":"playerChoice","objectKind":"space"},"radius":1,"amount":1}""")
            with { Target = new("self") };
        var areaRoom = TestRoom(package with { Effects = [areaEffect] });
        var areaFigure = NoticeFigure("area-actor", "area-group", "p1", Unit, 1, 1);
        areaRoom.Board.Figures.Add(areaFigure);
        var areaBatch = new RuleBatch("area-placement");
        var areaRules = new RuleBatchContext(areaRoom, areaRoom.Board, "p1", null, new RuleHooks(), areaBatch);
        var areaSource = new ActiveEffect(areaEffect.Id, RuleHookScope.P1, 0, areaEffect, "演习效果", "p1", areaFigure.Id);
        var areaState = new EffectContinuation(areaSource, new(RuleTiming.ActivationStart, "area-placement", null), new(Values: []));
        areaState.Steps.Add(new(areaEffect.Operations[0], null));

        new EffectExecution(areaRules, areaState).Continue();

        Assert.Equal("请选择效果目标位置", areaBatch.Choice!.Prompt);
    }

    [Fact]
    public async Task PlacementFitsEachLegalOrientationAroundTheSelectedCell()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("placement", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"place","target":{"kind":"self"},"fitAroundDestination":true,
             "destination":{"kind":"playerChoice","objectKind":"space","range":1,"anchor":"source.figure"}}
            """);
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Map = room.Board.Map with { Width = 5, Height = 3, Terrain = [".....", ".....", "....."], Edges = [] };
        var figure = NoticeFigure("large", "group", "p1", Unit, 0, 1) with { W = 2 };
        room.Board.Figures.AddRange([figure, NoticeFigure("right", "enemy", "p2", Enemy, 3, 1),
            NoticeFigure("below", "enemy", "p2", Enemy, 2, 2)]);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", figure.Id);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "placement", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));
        state.Selections["destination"] = "cell:2:1";
        var batch = new RuleBatch("placement");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);

        new EffectExecution(rules, state).Continue();

        Assert.Equal(new[] { "第 2 行第 2 列、第 2 行第 3 列", "第 1 行第 3 列、第 2 行第 3 列" },
            batch.Choice!.Options.Select(option => option.Label));
        Assert.Collection(batch.Choice.Options, o => Assert.True(o is { W: 2, H: 1 }),
            o => Assert.True(o is { W: 1, H: 2 }));
        state.Selections["placementFootprint"] = batch.Choice.Options[1].Id;
        var resumed = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new RuleBatch("placement"));
        new EffectExecution(resumed, state).Continue();

        var placed = Assert.Single(room.Board.Figures, item => item.Id == figure.Id);
        Assert.Equal((2, 0, 1, 2), (placed.X, placed.Y, placed.W, placed.H));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task PlacementMustSucceedBeforeTheOptionalAttack(int range, bool attack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("advance-and-attack", "unit", Unit, RuleTiming.EffectActivate,
            $$"""
            {"type":"place","target":{"kind":"self"},"requireCandidate":true,"fitAroundDestination":true,
             "destination":{"kind":"playerChoice","objectKind":"space","anchor":"source.figure","range":{{range}}},
             "onPlaced":[{"type":"extraAttack","attacker":{"kind":"self"},"optional":true,
                          "attack":{"type":"melee","dice":["strike"] } }]}
            """) with
        {
            Mode = "activated",
            Cost = new("action", 1) { CountsAsAttack = true }
        };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package, blueHealth: 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var enemy = (await Place(red, "p2", 3, 1, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (range == 0)
        {
            Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
            Assert.Equal(2, table.Action.ActionsLeft);
            return;
        }

        var option = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.DoesNotContain(table.Action.Choice!.Options!, candidate => candidate.Id is "cell:1:1" or "attack");
        table = await red.Apply(Choose(table, "cell:2:1"), token);
        var moved = Assert.Single(table.Figures, figure => figure.Id == group.FigureIds[0]);
        Assert.Equal((2, 1), (moved.X, moved.Y));
        Assert.Contains(table.Action.Choice!.Options!, candidate => candidate.Id == "attack");
        table = await red.Apply(Choose(table, attack ? "attack" : "@skip"), token);
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var response = choice.Options!.FirstOrDefault(candidate => candidate.Id == "finish") ?? choice.Options![0];
            table = await red.Apply(Choose(table, response.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.DoesNotContain(table.Action.Available, candidate => candidate.Enabled && candidate.Type is "attack" or "effect.activate");
        if (attack)
            Assert.Equal(enemy, Assert.Single(table.Rolls).Target?.Id);
        else
            Assert.Empty(table.Rolls);
    }

    [Theory]
    [InlineData(4, null, false)]
    [InlineData(2, "cell:2:1", false)]
    [InlineData(3, "cell:2:1", false)]
    [InlineData(3, "cell:2:1", true)]
    [InlineData(3, "@skip", false)]
    public async Task PushAndAttackRequiresAnAdjacentLandingAndKeepsTheChosenTarget(
        int enemyX, string? destination, bool stunOnPush)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("pull-and-strike", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"move","target":{"kind":"enemy","objectKind":"figure","range":3,"lineOfSight":true,"baseSize":{"w":1,"h":1}},
             "mode":"push","points":1,"requireCandidate":true,"allowStay":true,"optional":true,
             "storeAs":"pulled",
             "destination":{"kind":"adjacent","objectKind":"space","anchor":"source.figure"}}
            """,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"context","selector":"pulled"},
             "weapon":"melee"}
            """) with { Mode = "activated", Cost = new("action", 1) { CountsAsAttack = true } };
        var entry = Effect("stall", "scenario", "supplies", RuleTiming.FigureEnterSpace,
            """{"type":"applyCondition","conditionId":"stun","target":{"kind":"context","selector":"activation.figure"}}""") with
        {
            Conditions = new("compare") { Ref = "movement.mode", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("push") }
        };
        var room = await Create(http, token, stunOnPush ? [effect, entry] : [effect], package =>
        {
            var configured = NestedAttackPackage(package, blueHealth: 20);
            var map = configured.Maps[0];
            return configured with
            {
                Conditions = [.. configured.Conditions, new("stun", "眩晕", "#8866aa")],
                Units = configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Figures = 1, Attack = new("melee", ["strike"]) }
                    : unit with { Figures = 1 }).ToArray(),
                Maps = [map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. configured.Maps.Skip(1)]
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var enemy = (await Place(red, "p2", enemyX, 1, token)).FigureIds[0];
        var other = destination is null ? null : (await Place(red, "p2", 1, 0, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (destination is null)
        {
            Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
            Assert.Equal(2, table.Action.ActionsLeft);
            return;
        }

        // 另一枚近战目标同样可攻击，后续攻击仍须锁定选中的棋子。
        var option = Assert.Single(table.Action.Available, item => item.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.Contains(table.Action.Choice!.Options!, candidate => candidate.Id == other);
        table = await red.Apply(Choose(table, enemy), token);
        Assert.DoesNotContain(table.Action.Choice!.Options!, candidate => candidate.Id == $"cell:{enemyX}:1" && enemyX > 2);
        table = await red.Apply(Choose(table, destination), token);
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var response = choice.Options!.FirstOrDefault(candidate => candidate.Id == "finish") ?? choice.Options![0];
            table = await red.Apply(Choose(table, response.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(1, table.Action.ActionsLeft);
        if (destination == "@skip" || stunOnPush)
            Assert.Empty(table.Rolls);
        else
            Assert.Equal(enemy, Assert.Single(table.Rolls).Target?.Id);
        if (stunOnPush)
            Assert.Contains("stun", table.Figures.Single(figure => figure.Id == actor.FigureIds[0]).Conditions);
        var target = Assert.Single(table.Figures, figure => figure.Id == enemy);
        Assert.Equal((destination == "@skip" ? enemyX : 2, 1), (target.X, target.Y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveCanEnterAFilteredOccupiedSpaceAndContinueUsingTheSavedFigure(bool includeSmallTargets)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("occupied-move", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"move","target":{"kind":"self"},"points":3,
             "occupiedTarget":{"kind":"range","objectKind":"figure","relation":"enemy","range":3,
                               "anchor":"source.figure","baseSize":{"w":1,"h":1}},
             "storeOccupiedAs":"entered","requireCandidate":true}
            """,
            """
            {"type":"move","target":{"kind":"context","selector":"entered"},"mode":"push","points":1,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},
             "target":{"kind":"context","selector":"entered"},"weapon":"melee"}
            """) with { Mode = "activated", Cost = new("action", 1) { CountsAsAttack = true } };
        var room = await Create(http, token, [effect], package =>
        {
            var configured = NestedAttackPackage(package, blueHealth: 20);
            var largeEnemy = configured.Units.Single(unit => unit.Id == Enemy) with
            {
                Id = "large-enemy",
                Name = "重装兵",
                Size = new(2, 1)
            };
            var map = configured.Maps[0];
            return configured with
            {
                Units = [.. configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Attack = new("melee", ["strike"]) }
                    : unit), largeEnemy],
                Maps = [map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. configured.Maps.Skip(1)]
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var largeGroup = await red.Apply(new { type = "group.create", unitDefId = "large-enemy", owner = "p2" }, token);
        var largeFigureId = largeGroup.Groups[^1].FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId = largeFigureId,
            x = includeSmallTargets ? 4 : 2, y = 1 }, token);
        GroupView? firstTarget = null;
        GroupView? secondTarget = null;
        if (includeSmallTargets)
        {
            firstTarget = await Place(red, "p2", 2, 1, token);
            secondTarget = await Place(red, "p2", 1, 2, token);
        }

        var table = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var effectOption = table.Action.Available.SingleOrDefault(option => option.Type == "effect.activate");
        if (!includeSmallTargets)
        {
            Assert.Null(effectOption);
            return;
        }

        Assert.NotNull(effectOption);
        table = await red.Apply(new { type = "effect.activate", effectId = effectOption.Id }, token);
        Assert.Equal("effect", table.Action.Choice!.Kind);
        Assert.Contains(table.Action.Choice.Options!, option => option.Id == firstTarget!.FigureIds[0]);
        Assert.Contains(table.Action.Choice.Options!, option => option.Id == secondTarget!.FigureIds[0]);
        Assert.DoesNotContain(table.Action.Choice.Options!, option => option.Id == largeFigureId);

        table = await red.Apply(Choose(table, firstTarget!.FigureIds[0]), token);
        Assert.Equal((2, 1), (table.Figures.Single(figure => figure.Id == actor.FigureIds[0]).X,
            table.Figures.Single(figure => figure.Id == actor.FigureIds[0]).Y));
        Assert.Contains(table.Action.Choice!.Options!, option => option.Id == "cell:3:1" && option.Cell is { X: 3, Y: 1 });
        table = await red.Apply(Choose(table, "cell:3:1"), token);
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var response = choice.Options!.FirstOrDefault(option => option.Id == "finish") ?? choice.Options![0];
            table = await red.Apply(Choose(table, response.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal((2, 1), (table.Figures.Single(figure => figure.Id == actor.FigureIds[0]).X,
            table.Figures.Single(figure => figure.Id == actor.FigureIds[0]).Y));
        Assert.Equal((3, 1), (table.Figures.Single(figure => figure.Id == firstTarget.FigureIds[0]).X,
            table.Figures.Single(figure => figure.Id == firstTarget.FigureIds[0]).Y));
        Assert.Single(table.Rolls, roll => roll.Target?.Id == firstTarget.FigureIds[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnterSpacePushUsesTheEnteredCellAndIsOptionalOncePerActivation(bool skipFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var push = Effect("make-room", "unit", Unit, RuleTiming.FigureEnterSpace, """
            {"type":"move","target":{"kind":"adjacent","objectKind":"figure","anchor":"movement.enteredSpaces",
             "baseSize":{"w":1,"h":1},"excludeRef":"source.figure"},
             "mode":"push","points":1,"optional":true,"requireCandidate":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """) with
        {
            Conditions = new("all") { All = [
                new("compare") { Ref = "movement.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) },
                new("compare") { Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            ] },
            Limits = new(PerActivation: 1)
        };
        var room = await Create(http, token, [push], package =>
        {
            var map = package.Maps[0];
            return package with
            {
                Units = package.Units.Select(unit => unit with { Figures = 1, Speed = 4 }).ToArray(),
                Maps = [map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. package.Maps.Skip(1)]
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        var first = (await Place(red, "p2", 2, 2, token)).FigureIds[0];
        var second = (await Place(red, "p2", 4, 2, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);

        // 最终停在 4:1。第一个响应仍以实际进入的 2:1 查相邻棋子。
        var table = await red.Apply(new { type = "figure.move", figureId, x = 4, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 }, new { x = 4, y = 1 } } }, token);
        Assert.Contains(table.Action.Choice!.Options!, option => option.Id == "cell:2:3");
        table = await red.Apply(Choose(table, skipFirst ? "@skip" : "cell:2:3"), token);
        if (skipFirst)
        {
            table = await red.Apply(Choose(table, second), token);
            Assert.DoesNotContain(table.Action.Choice!.Options!, option => option.Id == "cell:4:4");
            table = await red.Apply(Choose(table, "cell:4:3"), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(skipFirst ? 2 : 3, table.Figures.Single(figure => figure.Id == first).Y);
        Assert.Equal(skipFirst ? 3 : 2, table.Figures.Single(figure => figure.Id == second).Y);
        Assert.Equal(1, table.Action.MovementPoints);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(false, true)]
    public async Task SkirmishSetupResolvesBeforeTheFirstActivation(bool confirmSetup, bool skipRound = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("assign-shield", "unit", Unit, RuleTiming.SkirmishSetupComplete, """
                {"type":"choose","choiceId":"leader","required":true,"prompt":"选择领队",
                 "source":{"kind":"ally","objectKind":"figure","tagsAny":["leader"]}}
                """, """
                {"type":"changeMarker","markerId":"power.block","delta":1,
                 "target":{"kind":"context","selector":"choice.leader","objectKind":"figure"}}
                """)
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Figures = 1 },
                Enemy => unit with { Figures = 1, Tags = ["leader"] },
                _ => unit
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "运输队", "p1", token);
        await blue.Join(room, "巡逻队", "p2", token);
        var source = await Place(red, "p1", 1, 1, token);
        var created = await red.Apply(new { type = "group.create", unitDefId = Enemy, owner = "p1" }, token);
        var leader = created.Groups[^1].FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId = leader, x = 2, y = 1 }, token);
        await Place(blue, "p2", 3, 1, token);
        var confirm = new { type = RuleTiming.SkirmishSetupComplete };
        var start = new { type = "activation.start", groupId = source.Id };
        Assert.False((await blue.Do(confirm, token)).Ok);

        var setup = skipRound ? await red.Apply(new { type = "round.end" }, token)
            : confirmSetup ? await red.Apply(confirm, token) : await red.Apply(start, token);
        Assert.Equal(1, setup.Round);
        Assert.Null(setup.Activation);
        Assert.Equal(leader, Assert.Single(setup.Action.Choice!.Options!).Id);
        var resolved = await red.Apply(Choose(setup, leader), token);
        Assert.Null(resolved.Activation);
        var marker = Assert.Single(resolved.Figures.Single(figure => figure.Id == leader).Markers!);
        Assert.Equal(("power.block", 1), (marker.Id, marker.Count));
        Assert.False((await red.Do(confirm, token)).Ok);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Figures.Single(figure => figure.Id == leader).Markers ?? []);
        Assert.Contains(undone.Action.Available, option => option.Type == RuleTiming.SkirmishSetupComplete && option.Enabled);
        setup = await red.Apply(confirm, token);
        await red.Apply(Choose(setup, leader), token);
        var started = await red.Apply(start, token);
        Assert.Equal(source.Id, started.Activation!.GroupId);
        Assert.Null(started.Action.Choice);
    }

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("friendly")]
    [InlineData("undo")]
    public async Task MovementCommandOffersAdjacentUsersForEachEnemyStep(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var friendly = mode == "friendly";
        var card = friendly ? "p1-card-01" : "p2-card-01";
        var effect = Effect("entry", "card", card, RuleTiming.FigureEnterSpace,
            """{"type":"changeMarker","markerId":"watch","delta":1,"target":{"kind":"self"}}""",
            """{"type":"changeMarker","markerId":"seen","delta":1,"target":{"kind":"context","selector":"movement.figure"}}""") with
        {
            Source = new("card", card) { CommandResponse = "support" },
            Conditions = new("hasTargets")
            {
                Target = new("adjacent") { Anchor = "movement.enteredSpaces", Relation = "self", ObjectKind = "figure" }
            }
        };
        var room = await Create(http, token, [effect], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var owner = friendly ? "p1" : "p2";
        var mover = (await Place(red, "p1", 1, 1, token)).Id;
        var near = await Place(red, owner, 2, 2, token);
        await Place(red, owner, 6, 2, token);
        var holder = friendly ? red : blue;
        await holder.Apply(new { type = "card.add", defId = card, zoneId = owner + "-hand" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = mover }, token);
        var figureId = start.Groups.Single(g => g.Id == mover).FigureIds[0];
        await red.Apply(new { type = "action.move" }, token);
        var view = await red.Apply(new
        {
            type = "figure.move", figureId, x = 4, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 }, new { x = 4, y = 1 } }
        }, token);
        if (!friendly)
        {
            Assert.Null(view.Action.Choice!.Options);
            var prompt = await blue.View(v => v.Seq == view.Seq, token);
            var route = Assert.IsType<MovementView>(view.Action.PendingMovement);
            Assert.Equal(figureId, route.FigureId);
            Assert.Equal("move", route.Mode);
            Assert.Equal(new MovementStep[] { new(1, 1, 1, 1), new(2, 1, 1, 1) }, route.Path);
            Assert.Equal(route.Path, prompt.Action.PendingMovement!.Path);
            if (mode == "undo")
            {
                var undone = await red.Apply(new { type = "undo" }, token);
                Assert.Null(undone.Action.PendingMovement);
                Assert.Equal(1, undone.Figures.Single(f => f.Id == figureId).X);
                return;
            }
            Assert.Equal(new[] { "@skip", near.FigureIds[0] }.Order(), prompt.Action.Choice!.Options!.Select(o => o.Id).Order());
            view = await blue.Apply(Choose(prompt, mode == "play" ? near.FigureIds[0] : "@skip"), token);
            if (mode == "skip")
            {
                Assert.Equal(prompt.Seq, view.Seq);
                var next = view.Action.PendingMovement!;
                Assert.Equal(route.Path, next.Path[..2]);
                Assert.Equal(3, next.Path.Length);
                Assert.Equal(new MovementStep(3, 1, 1, 1), next.Path[^1]);
                view = await blue.Apply(Choose(view, "@skip"), token);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Null(view.Action.PendingMovement);
        var finished = Assert.Single(view.Log, entry => entry.Seq == view.Seq && entry.Movement?.FigureId == figureId);
        Assert.Equal(4, finished.Movement!.Path.Length);
        Assert.Equal(new MovementStep(4, 1, 1, 1), finished.Movement.Path[^1]);
        Assert.Equal(mode == "play", view.Figures.Single(f => f.Id == figureId).Markers?.Any(m => m.Id == "seen") == true);
        Assert.Equal(mode == "play", view.Figures.Single(f => f.Id == near.FigureIds[0]).Markers?.Any(m => m.Id == "watch") == true);
    }

    private static EffectDef ExitResponse(string card) =>
        Effect("exit", "card", card, RuleTiming.FigureBeforeLeaveSpace,
            """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"context","selector":"movement.figure"},"requireCandidate":true}""",
            """{"type":"applyCondition","target":{"kind":"self"},"conditionId":"stun"}""") with
        {
            Source = new("card", card) { CommandResponse = "support" },
            Conditions = new("hasTargets")
            {
                Target = new("adjacent") { Anchor = "movement.leftSpaces", Relation = "self", ObjectKind = "figure" }
            }
        };

    [Theory]
    [InlineData("mover")]
    [InlineData("inserted")]
    [InlineData("stop")]
    [InlineData("pushed")]
    [InlineData("skip")]
    [InlineData("remove")]
    [InlineData("remove-with-ally")]
    public async Task MassiveExitCommandPrecedesMovementAndDisplacement(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var removesOccupant = mode is "remove" or "remove-with-ally";
        var attacksMover = mode is "mover" or "inserted" or "stop";
        var seat = attacksMover ? "p2" : "p1";
        var card = seat + "-card-01";
        var effects = new List<EffectDef> { ExitResponse(card) };
        if (mode == "inserted")
            effects.Add(Effect("advance", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}"""));
        var room = await Create(http, token, [.. effects], demo =>
        {
            var configured = NestedAttackPackage(demo, mode == "stop" ? 1 : 20, removesOccupant ? 1 : 20);
            return configured with
            {
                Conditions = [.. demo.Conditions, new("stun", "眩晕", "#8866aa")],
                Maps = demo.Maps.Select(map => map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() }).ToArray(),
                Cards = demo.Cards.Select(c => c.Id == card ? c with
                    { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
                Units = configured.Units.Select(u => u with { Size = new(1, 1), Figures = 1,
                    Massive = u.Id == Unit, Attack = u.Attack with { Type = "melee" } }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var mover = group.FigureIds[0];
        var occupant = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        if (mode == "remove-with-ally")
            await Place(blue, "p2", 7, 1, token);
        var holder = attacksMover ? blue : red;
        var user = attacksMover ? occupant : mover;
        await holder.Apply(new { type = "card.add", defId = card, zoneId = seat + "-hand" }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var activation = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var start = mode == "inserted" ? activation : await red.Apply(new { type = "action.move" }, token);
        var view = mode == "inserted" ? await red.Apply(Choose(start, "cell:2:1"), token)
            : await red.Apply(new { type = "figure.move", figureId = mover, x = 2, y = 1 }, token);
        for (var step = 0; step < (mode == "stop" ? 1 : 2); step++)
        {
            var response = (step == 0) == attacksMover;
            var player = response ? holder : blue;
            var choice = view.Action.Choice?.Options is not null
                ? view : await player.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
            Assert.Equal(1, choice.Figures.Single(f => f.Id == mover).X);
            Assert.Equal(2, choice.Figures.Single(f => f.Id == occupant).X);
            Assert.Equal(start.Action.MovementPoints, choice.Action.MovementPoints);
            if (response)
            {
                Assert.Equal(new[] { "@skip", user }.Order(), choice.Action.Choice!.Options!.Select(o => o.Id).Order());
                view = await holder.Apply(Choose(choice, mode == "skip" ? "@skip" : user), token);
            }
            else
            {
                Assert.Equal("figure.massivePush", choice.Action.Choice?.Kind);
                var destination = Assert.Single(choice.Action.Choice.Options!, o => o.Cell is { X: 3, Y: 1 });
                view = await blue.Apply(Choose(choice, destination.Id), token);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode != "skip", view.Figures.Single(f => f.Id == user).Conditions?.Contains("stun") == true);
        Assert.Equal(mode == "skip" ? 0 : 1, view.Rolls.Count);
        var actor = view.Figures.Single(f => f.Id == mover);
        var pushed = view.Figures.Single(f => f.Id == occupant);
        Assert.Equal(mode == "stop", actor.Defeated);
        Assert.Equal(removesOccupant, pushed.Defeated);
        // 离格前的反击已让对方全灭时立即结束。对方还有其他棋子才继续走入空格。
        if (mode == "remove")
        {
            Assert.Equal("p1", view.SkirmishResult?.Winner);
            Assert.Equal(1, actor.X);
        }
        else if (!actor.Defeated)
        {
            Assert.Null(view.SkirmishResult);
            Assert.Equal(2, actor.X);
        }
        if (!pushed.Defeated)
            Assert.Equal(mode == "stop" ? 2 : 3, pushed.X);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Figures.Single(f => f.Id == mover).X);
        Assert.Equal(2, undone.Figures.Single(f => f.Id == occupant).X);
        Assert.Empty(undone.Rolls);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("later")]
    [InlineData("inserted")]
    [InlineData("push")]
    [InlineData("lethal")]
    [InlineData("skip")]
    [InlineData("friendly")]
    [InlineData("distant")]
    [InlineData("pushLater")]
    public async Task ExitCommandAttacksFromThePreviousStepBeforeSpendingPoints(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var friendly = mode == "friendly";
        var card = friendly ? "p1-card-01" : "p2-card-01";
        var effect = ExitResponse(card);
        var effects = new List<EffectDef> { effect };
        var free = mode is "inserted" or "push" or "pushLater";
        if (free)
            effects.Add(Effect("advance", "unit", Unit, RuleTiming.ActivationStart, mode == "inserted"
                ? """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":2}"""
                : """{"type":"move","target":{"kind":"self"},"mode":"push","points":2,"destination":{"x":3,"y":1}}"""));
        var room = await Create(http, token, [.. effects], demo =>
        {
            var configured = NestedAttackPackage(demo, redHealth: mode == "lethal" ? 1 : 20);
            return configured with
            {
                Conditions = [.. demo.Conditions, new("stun", "眩晕", "#8866aa")],
                Maps = demo.Maps.Select(map => map with { Edges = [],
                    Terrain = Enumerable.Range(0, map.Height)
                        .Select(y => new string(mode == "pushLater" && y == 0 ? '_' : '.', map.Width)).ToArray() }).ToArray(),
                Cards = demo.Cards.Select(c => c.Id == card ? c with
                    { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
                Units = configured.Units.Select(u => u with { Size = new(1, 1), Figures = 1,
                    Attack = u.Attack with { Type = "melee" } }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        var owner = friendly ? "p1" : "p2";
        var watcher = (await Place(red, owner, mode switch { "later" or "pushLater" => 3, "distant" => 6, _ => 0 }, 2, token)).FigureIds[0];
        await Place(red, "p2", 6, 3, token);
        await (friendly ? red : blue).Apply(new { type = "card.add", defId = card, zoneId = owner + "-hand" }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var activation = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var start = free ? activation : await red.Apply(new { type = "action.move" }, token);
        var view = mode == "inserted" ? await red.Apply(Choose(start, "cell:3:1"), token)
            : free ? start : await red.Apply(new { type = "figure.move", figureId, x = 3, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 } } }, token);
        if (mode is not ("friendly" or "distant"))
        {
            Assert.Null(view.Action.Choice!.Options);
            Assert.Null(view.Action.Choice.Prompt);
            var walked = mode is "later" or "pushLater" ? 1 : 0;
            if (walked == 0)
                Assert.Null(view.Action.PendingMovement);
            else
            {
                var route = Assert.IsType<MovementView>(view.Action.PendingMovement);
                Assert.Equal(free ? "push" : "move", route.Mode);
                Assert.Equal(free ? 0 : 1, route.Cost);
                Assert.Equal(2, route.Path.Length);
                Assert.Equal(2, route.Path[^1].X);
            }
            Assert.Equal(1 + walked, view.Figures.Single(f => f.Id == figureId).X);
            Assert.Equal(start.Action.MovementPoints - (free ? 0 : walked), view.Action.MovementPoints);
            var prompt = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
            Assert.Equal(new[] { "@skip", watcher }.Order(), prompt.Action.Choice!.Options!.Select(o => o.Id).Order());
            view = await blue.Apply(Choose(prompt, mode == "skip" ? "@skip" : watcher), token);
        }
        var played = free || mode is "first" or "later" or "lethal";
        Assert.Null(view.Action.Choice);
        Assert.Equal(played, view.Figures.Single(f => f.Id == watcher).Conditions?.Contains("stun") == true);
        Assert.Equal(played ? 1 : 0, view.Rolls.Count);
        var mover = view.Figures.Single(f => f.Id == figureId);
        Assert.Equal(mode == "lethal", mover.Defeated);
        if (!mover.Defeated)
        {
            Assert.Equal(3, mover.X);
            Assert.Equal(start.Action.MovementPoints - (free ? 0 : 2), view.Action.MovementPoints);
        }
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(1, undo.Figures.Single(f => f.Id == figureId).X);
        if (!free)
            Assert.Equal(start.Action.MovementPoints, undo.Action.MovementPoints);
        Assert.DoesNotContain("stun", undo.Figures.Single(f => f.Id == watcher).Conditions ?? []);
    }

    [Theory]
    [InlineData(false, false, 1, 1, 2, 1, 1)]
    [InlineData(false, false, 2, 1, 1, 1, 1)]
    [InlineData(false, false, 2, 1, 2, 2, 1)]
    [InlineData(false, false, 2, 2, 2, 1, 1)]
    [InlineData(false, false, 1, 1, 2, 2, 0)]
    [InlineData(false, false, 1, 2, 2, 1, 1)]
    [InlineData(false, false, 2, 1, 1, 2, 1)]
    [InlineData(false, false, 1, 1, 2, 0, 0)]
    [InlineData(true, false, 1, 2, 2, 1, 0)]
    [InlineData(false, false, 2, 1, 3, 1, 0)]
    [InlineData(true, false, 1, 1, 2, 1, 0)]
    [InlineData(false, true, 1, 1, 2, 1, 0)]
    [InlineData(false, false, 1, 1, 3, 1, 1, false, true)]
    [InlineData(false, false, 1, 1, 2, 2, 2, false, true)]
    [InlineData(false, false, 0, 1, 1, 1, 1, true)]
    [InlineData(false, false, 1, 1, 2, 1, 0, true)]
    public async Task CrossingTerrainUsesEachStepAndCurrentMovementAbilities(bool mobile, bool massive,
        int startX, int startY, int x, int y, int hits, bool wide = false, bool viaMiddle = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var entry = Effect("crossing", "scenario", "supplies", RuleTiming.FigureEnterSpace,
            """{"type":"strain","target":{"kind":"context","selector":"movement.figure"},"amount":2}""") with
        {
            Mode = "passive",
            Conditions = new("all") { All = [
                new("compare") { Ref = "movement.mode", Operator = "eq", Value = JsonSerializer.SerializeToElement("voluntary") },
                new("compare") { Ref = "movement.crossedImpassable", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) },
                new("compare") { Ref = "movement.figure.mobile", Operator = "eq", Value = JsonSerializer.SerializeToElement(false) },
                new("compare") { Ref = "movement.figure.massive", Operator = "eq", Value = JsonSerializer.SerializeToElement(false) }
            ] }
        };
        var flight = Effect("flight", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"round"}}""");
        var room = await Create(http, token, mobile ? [entry, flight] : [entry], package =>
        {
            var map = package.Maps[0];
            return package with
            {
                Units = package.Units.Select(u => u.Id == Unit ? u with { Figures = 1, Health = 8, Massive = massive, Size = new(wide ? 2 : 1, 1) } : u).ToArray(),
                Maps = [map with
                {
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray(),
                    Edges = [new("v:2,1", "impassable", false) { PassThrough = [new()] },
                        new("h:2,2", "impassable", false) { PassThrough = [new()] }]
                }, .. package.Maps.Skip(1)]
            };
        }, mode: "campaign");
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var group = await Place(red, "p1", startX, startY, token);
        var figureId = group.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var path = viaMiddle
            ? new[] { new { x = 2, y = 1 }, new { x, y } } : [new { x, y }];
        var moved = await red.Apply(new { type = "figure.move", figureId, x, y, path }, token);
        var figure = moved.Figures.Single(item => item.Id == figureId);
        Assert.Equal((x, y, hits * 2), (figure.X, figure.Y, figure.Damage));
        var undo = await red.Apply(new { type = "undo" }, token);
        var restored = undo.Figures.Single(item => item.Id == figureId);
        Assert.Equal((startX, startY, 0), (restored.X, restored.Y, restored.Damage));
    }

    [Theory]
    [InlineData(2, 2, false, 1)]
    [InlineData(3, 2, false, 0)]
    [InlineData(3, 3, false, 1)]
    [InlineData(3, 4, true, 1)]
    [InlineData(3, 2, false, 0, true)]
    [InlineData(3, 3, false, 1, true)]
    public async Task DestinationEffectUsesOnlyTheFinalFootprint(int endX, int hazardX, bool wide, int damage,
        bool push = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("arrival", "scenario", "supplies", RuleTiming.FigureEnterSpace,
            """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":1}""") with
        {
            Mode = "passive",
            Conditions = new("all") { All = [
                new("compare") { Ref = "movement.lastStep", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) },
                new("hasTargets") { Target = new("context") { Selector = "movement.toSpaces",
                    ObjectKind = "space", Anchor = $"cell:{hazardX}:1", Range = 0 } }
            ] }
        };
        var advance = Effect("advance", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"move","target":{"kind":"self"},"mode":"push","points":2,"destination":{"x":3,"y":1}}""");
        var room = await Create(http, token, push ? [effect, advance] : [effect], package =>
        {
            var map = package.Maps[0];
            return package with
            {
                Units = package.Units.Select(u => u.Id == Unit ? u with { Figures = 1, Size = new(wide ? 2 : 1, 1) } : u).ToArray(),
                Maps = [map with { Edges = [], Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. package.Maps.Skip(1)]
            };
        }, mode: "campaign");
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var figureId = group.FigureIds[0];
        var moved = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (!push)
        {
            await red.Apply(new { type = "action.move" }, token);
            var path = Enumerable.Range(2, endX - 1).Select(x => new { x, y = 1 }).ToArray();
            moved = await red.Apply(new { type = "figure.move", figureId, x = endX, y = 1, path }, token);
        }
        var figure = moved.Figures.Single(item => item.Id == figureId);
        Assert.Equal((endX, damage), (figure.X, figure.Damage));
        var undone = await red.Apply(new { type = "undo" }, token);
        var restored = undone.Figures.Single(item => item.Id == figureId);
        Assert.Equal((1, 0), (restored.X, restored.Damage));
    }

    [Fact]
    public async Task EnterSpaceTargetsUseTheStepCellWhenTheMoverHasContinued()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("spot-movement", "unit", Unit, RuleTiming.FigureEnterSpace, """
                {"type":"changeMarker","markerId":"spotted","delta":1,
                 "target":{"kind":"self","objectKind":"figure","anchor":"movement.enteredSpaces","range":1}}
                """) with
            {
                Conditions = new("all") { All = [
                    new("compare") { Ref = "movement.figure.owner", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement("p2") },
                    new("compare") { Ref = "movement.mode", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement("voluntary") }
                ] }
            }
        ], package =>
        {
            var map = package.Maps[0];
            return package with
            {
                Units = package.Units.Select(unit => unit with { Figures = 1 }).ToArray(),
                Maps = [map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. package.Maps.Skip(1)]
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        await blue.Join(room, "运输队", "p2", token);
        var observer = await Place(red, "p1", 2, 2, token);
        var mover = await Place(blue, "p2", 1, 1, token);
        await red.Apply(new { type = "activation.start", groupId = observer.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        await blue.Apply(new { type = "action.move" }, token);

        var moved = await blue.Apply(new
        {
            type = "figure.move", figureId = mover.FigureIds[0], x = 4, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 }, new { x = 4, y = 1 } }
        }, token);
        var sentry = moved.Figures.Single(figure => figure.Id == observer.FigureIds[0]);
        var marker = Assert.Single(sentry.Markers!);
        Assert.Equal(("spotted", 2), (marker.Id, marker.Count));
    }

    [Theory]
    [InlineData("self", "cell:2:1", 3, 1, 3)]
    [InlineData("self", "cell:2:2", 2, 2, 2)]
    [InlineData("enemy", "cell:3:1", 2, 1, 2)]
    public async Task PaidMovementResumesFromTheEnteredSpaceAfterRestart(string responseTarget,
        string destination, int x, int y, int spent)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        string figureId;
        TableView ready;
        TableView pending;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            var reposition = Effect("reposition", "unit", Enemy, RuleTiming.FigureEnterSpace, $$"""
                {"type":"place","target":{"kind":"{{responseTarget}}","objectKind":"figure"},
                 "destination":{"kind":"playerChoice","objectKind":"space","anchor":"movement.toSpace","range":1}
                 }
                """) with
            {
                Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("cell:2:1") }
            };
            var crossed = Effect("crossed", "unit", Enemy, RuleTiming.FigureEnterSpace,
                """{"type":"changeMarker","markerId":"crossed","delta":1,"target":{"kind":"self"}}""") with
            {
                Conditions = new("compare") { Ref = "movement.toSpace", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("cell:3:1") }
            };
            room = await Create(http, token, [reposition, crossed], package =>
            {
                var map = package.Maps[0];
                var terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray();
                terrain[1] = "..~" + new string('.', map.Width - 3);
                return package with
                {
                    Units = package.Units.Select(unit => unit with { Figures = 1 }).ToArray(),
                    Maps = [map with { Edges = [], Terrain = terrain }, .. package.Maps.Skip(1)]
                };
            });
            await using var red = new TableSession(app);
            await using var blue = new TableSession(app, playerId);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var other = await Place(red, "p1", 1, 3, token);
            var mover = await Place(blue, "p2", 1, 1, token);
            await red.Apply(new { type = "activation.start", groupId = other.Id }, token);
            await red.Apply(new { type = "activation.end" }, token);
            await blue.Apply(new { type = "activation.start", groupId = mover.Id }, token);
            ready = await blue.Apply(new { type = "action.move" }, token);
            figureId = mover.FigureIds[0];

            pending = await blue.Apply(new
            {
                type = "figure.move", figureId, x = 3, y = 1,
                path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 } }
            }, token);
            Assert.NotNull(pending.Action.Choice);
            Assert.Equal((2, 1), Position(pending));
            Assert.Equal(ready.Action.MovementPoints - 2, pending.Action.MovementPoints);
            Assert.Equal((2, 1), Position(await red.View(view => view.Seq == pending.Seq, token)));
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var choice = await restored.Connect(room, "蓝方", token);
        Assert.Equal(pending.Action.PendingMovement!.Path, choice.Action.PendingMovement!.Path);
        Assert.Equal(2, choice.Action.PendingMovement.Cost);
        Assert.Equal(pending.Action.Choice!.Id, choice.Action.Choice!.Id);
        var complete = await restored.Apply(Choose(choice, destination), token);
        Assert.Null(complete.Action.Choice);
        Assert.Equal((x, y), Position(complete));
        Assert.Equal(ready.Action.MovementPoints - spent, complete.Action.MovementPoints);
        var moved = complete.Figures.Single(figure => figure.Id == figureId);
        Assert.Equal(x == 3, moved.Markers?.Any(marker => marker.Id == "crossed") == true);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal((1, 1), Position(undone));
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);

        (int?, int?) Position(TableView view)
        {
            var figure = view.Figures.Single(figure => figure.Id == figureId);
            return (figure.X, figure.Y);
        }
    }

    [Fact]
    public async Task EnterSpaceCountsEachMatchingTokenInstanceOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("inspect-crate", "unit", Unit, RuleTiming.FigureEnterSpace, """
            {"type":"forEachTarget","limit":16,
             "target":{"kind":"range","objectKind":"token","tokenDefIds":["practice-crate"],
                       "anchor":"movement.enteredSpaces","range":0},
             "operations":[{"type":"markOnce","key":"inspection","scope":"task","limit":1,
                            "targetRef":"iteration.target","onSuccess":[
                 {"type":"changeMarker","markerId":"inspected","delta":1,"target":{"kind":"self"}}
             ]}]}
            """) with
        {
            Conditions = new("compare")
            {
                Ref = "movement.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
            }
        };
        var room = await Create(http, token, [effect], package =>
        {
            var map = package.Maps[0];
            return package with
            {
                Units = package.Units.Select(unit => unit with { Figures = 1 }).ToArray(),
                Tokens = [.. package.Tokens, new("practice-crate", "演习箱", null, null)],
                Maps = [map with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', map.Width), map.Height).ToArray() },
                    .. package.Maps.Skip(1)]
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        await red.Apply(new { type = "token.place", defId = "practice-crate", x = 2, y = 1 }, token);
        await red.Apply(new { type = "token.place", defId = "practice-crate", x = 3, y = 1 }, token);
        await red.Apply(new { type = "token.place", defId = "practice-crate", x = 4, y = 1, faceUp = false }, token);
        await red.Apply(new { type = "token.place", label = "演习旗", x = 2, y = 1 }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new
        {
            type = "figure.move", figureId, x = 4, y = 1,
            path = new[] { new { x = 2, y = 1 }, new { x = 3, y = 1 }, new { x = 4, y = 1 } }
        }, token);
        Assert.Equal(2, Inspections(moved));

        await red.Apply(new { type = "token.place", defId = "practice-crate", x = 2, y = 1 }, token);
        await red.Apply(new { type = "action.move" }, token);
        var back = new
        {
            type = "figure.move", figureId, x = 1, y = 1,
            path = new[] { new { x = 3, y = 1 }, new { x = 2, y = 1 }, new { x = 1, y = 1 } }
        };
        Assert.Equal(3, Inspections(await red.Apply(back, token)));
        Assert.Equal(2, Inspections(await red.Apply(new { type = "undo" }, token)));
        Assert.Equal(3, Inspections(await red.Apply(back, token)));

        int Inspections(TableView table) => table.Figures.Single(figure => figure.Id == figureId)
            .Markers?.Single(marker => marker.Id == "inspected").Count ?? 0;
    }

    [Theory]
    [InlineData("wall", true)]
    [InlineData("blocking", false)]
    public async Task AcrossWallTargetFindsOnlyTheCellBehindAWall(string edge, bool found)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var behindWall = new TargetSpec("playerChoice") { ObjectKind = "space", AcrossWall = true, Anchor = "source.figure" };
        var effect = Effect("breach", "scenario", "supplies", RuleTiming.EffectActivate,
            """{"type":"resource","resourceId":"threat","target":"p1","delta":1}""") with
        {
            Mode = "activated",
            Source = new("scenario", "supplies") { ActivationActor = true },
            Conditions = new("hasTargets") { Target = behindWall },
            Cost = new("action", 1)
        };
        var package = demo with
        {
            Effects = [effect],
            Maps = [demo.Maps[0] with { Width = 3, Height = 1, Terrain = ["..."], Edges = [new("v:1,0", edge, false)] }],
            Scenarios = demo.Scenarios.Select(scenario => scenario with { Tokens = [], Zones = [] }).ToArray()
        };
        PackageValidation.Validate(package);
        var invalid = effect with { Conditions = new("hasTargets") { Target = behindWall with { ObjectKind = "figure" } } };
        Assert.Contains("acrossWall",
            Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with { Effects = [invalid] })).Message);

        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board;
        var actor = NoticeFigure("actor", "actor-group", "p2", Enemy, 0, 0);
        board.Figures.Add(actor);
        board.Groups.Add(new(actor.GroupId, actor.Owner, actor.UnitDefId, actor.Label, false, [actor.Id]));
        board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 2, []) { Id = "breach-activation" };
        Assert.Equal(found, EffectRuntime.Options(room, "p2",
            new(board.Phase, "p2", null, null, null, 0, 2, 0, 0, [], null, null)).Any(option => option.Enabled));
    }

    [Fact]
    public async Task EmptySpaceTargetChecksTheFullBaseBeforeAnActionCanBePaid()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var emptyNeighbor = new TargetSpec("adjacent") { ObjectKind = "space", EmptySpaceOnly = true };
        var effect = Effect("place-signal", "scenario", "supplies", RuleTiming.EffectActivate,
            """
            {"type":"placeToken","tokenDefId":"practice-beacon",
             "destination":{"kind":"adjacent","objectKind":"space","emptySpaceOnly":true}}
            """) with
        {
            Mode = "activated",
            Source = new("scenario", "supplies") { ActivationActor = true },
            Conditions = new("hasTargets") { Target = emptyNeighbor },
            Cost = new("action", 1)
        };
        var package = demo with
        {
            Effects = [effect],
            Tokens = [.. demo.Tokens, new("practice-beacon", "演习信标", null, null)],
            Maps = [demo.Maps[0] with { Width = 4, Height = 1, Terrain = ["...."], Edges = [] }],
            Scenarios = demo.Scenarios.Select(scenario => scenario with { Tokens = [], Zones = [] }).ToArray()
        };
        PackageValidation.Validate(package);
        var invalid = effect with { Conditions = new("hasTargets") { Target = emptyNeighbor with { ObjectKind = "figure" } } };
        Assert.Contains("emptySpaceOnly",
            Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with { Effects = [invalid] })).Message);

        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board;
        var actor = NoticeFigure("actor", "actor-group", "p2", Enemy, 3, 0);
        var blocker = NoticeFigure("blocker", "blocker-group", "p1", Unit, 1, 0) with { W = 2 };
        board.Figures.AddRange([actor, blocker]);
        board.Groups.Add(new(actor.GroupId, actor.Owner, actor.UnitDefId, actor.Label, false, [actor.Id]));
        board.Activation = new(actor.GroupId, actor.Owner, actor.Id, 2, []) { Id = "place-signal-activation" };
        board.Tokens.Add(new("existing-marker", "practice-beacon", "演习信标", null, 2, 0, true, null));

        ActionOptionView[] Options() => EffectRuntime.Options(room, "p2",
            new(board.Phase, "p2", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();
        void Use(string id)
        {
            var rules = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), new(RoomState.NewId()));
            EffectRuntime.Activate(rules, id);
            rules.Drain();
        }

        Assert.Empty(Options());
        Assert.Throws<OperationError>(() => Use(effect.Id));
        Assert.Equal(2, board.Activation.ActionsLeft);

        board.Figures[1] = blocker with { X = 0 };
        Use(Assert.Single(Options()).Id);
        Assert.Equal(1, board.Activation.ActionsLeft);
        Assert.Equal(2, board.Tokens.Count(token => token is { DefId: "practice-beacon", X: 2, Y: 0 }));
    }

    [Fact]
    public async Task ChosenMovementPointCostUsesCurrentBalanceAndUndoesAsOneBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ability = Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":{"ref":"cost.movementPoints"}}""") with
        {
            Mode = "activated", Cost = new() { ChooseMovementPoints = true }
        };
        var room = await Create(http, token, [ability]);
        await using var player = new TableSession(app);
        await player.Join(room, "巡查队", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        static ActionOptionView? Option(TableView view) =>
            view.Action.Available.SingleOrDefault(item => item.Type == "effect.activate" && item.Enabled);
        Assert.Null(Option(started));
        var ready = await player.Apply(new { type = "action.move" }, token);
        var balance = ready.Action.MovementPoints;
        Assert.True(balance > 2);
        var use = new { type = "effect.activate", effectId = Option(ready)!.Id };
        var choice = await player.Apply(use, token);
        Assert.Equal(balance, choice.Action.MovementPoints);
        Assert.Equal(Enumerable.Range(1, balance).Select(n => n.ToString()),
            choice.Action.Choice!.Options!.Select(option => option.Id));
        var first = await player.Apply(Choose(choice, "2"), token);
        Assert.Equal(balance - 2, first.Action.MovementPoints);
        Assert.Equal(2, first.Trackers.Single(t => t.Id == "vp-p1").Value);
        var rest = await player.Apply(use, token);
        if (balance > 3)
            rest = await player.Apply(Choose(rest, (balance - 2).ToString()), token);
        Assert.Null(Option(rest));
        Assert.Equal(0, rest.Action.MovementPoints);
        Assert.Equal(balance, rest.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(balance - 2, undone.Action.MovementPoints);
        Assert.Equal(2, undone.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task MovementPointCostChecksBalanceAndUndoesPaymentWithActivationLimit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ability = Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Mode = "activated", Cost = new() { MovementPoints = 1 }, Limits = new(PerActivation: 2)
        };
        var room = await Create(http, token, [ability]);
        await using var player = new TableSession(app);
        await player.Join(room, "巡查队", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        await Place(player, "p1", 2, 1, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        static ActionOptionView? Option(TableView view) =>
            view.Action.Available.SingleOrDefault(item => item.Type == "effect.activate" && item.Enabled);
        Assert.Null(Option(started));
        var ready = await player.Apply(new { type = "action.move" }, token);
        Assert.True(ready.Action.MovementPoints > 2);
        var use = new { type = "effect.activate", effectId = Option(ready)!.Id };
        var first = await player.Apply(use, token);
        Assert.Equal(ready.Action.MovementPoints - 1, first.Action.MovementPoints);
        Assert.NotNull(Option(first));
        var second = await player.Apply(use, token);
        Assert.Equal(ready.Action.ActionsLeft, second.Action.ActionsLeft);
        Assert.Equal(ready.Action.MovementPoints - 2, second.Action.MovementPoints);
        Assert.Equal(2, second.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Null(Option(second));
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(first.Action.MovementPoints, undone.Action.MovementPoints);
        Assert.Equal(1, undone.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.NotNull(Option(undone));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("printed")]
    [InlineData("round")]
    [InlineData("skip")]
    [InlineData("cancel")]
    [InlineData("wrong")]
    [InlineData("free")]
    public async Task RepeatSpecialCommandOnlyChangesTheActivePaidAbilityLimit(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var response = Effect("repeat", "card", card, RuleTiming.ActivationStart,
            """{"type":"allowRepeatSpecialAction"}""") with
        {
            Source = new("card", card) { CommandResponse = "active" }
        };
        var ability = Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Mode = "activated", Cost = mode == "free" ? null : new("action", 1),
            Limits = mode switch
            {
                "printed" or "free" => new(PerActivation: 1),
                "round" => new(PerRound: 1),
                _ => null
            }
        };
        var room = await Create(http, token, [response, ability], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } }
                : mode == "cancel" && c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) }
                : c).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var owner = mode == "wrong" ? blue : red;
        var hand = mode == "wrong" ? "p2-hand" : "p1-hand";
        var added = await owner.Apply(new { type = "card.add", zoneId = hand, defId = card, count = 2 }, token);
        var id = added.Zones.Single(z => z.Id == hand).Cards[0].Id;
        Assert.False((await owner.Do(new { type = "card.playCommands",
            plays = new[] { new { cardId = id, figureId = group.FigureIds[0] } } }, token)).Ok);
        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (mode != "wrong")
        {
            var hidden = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Null(hidden.Action.Choice!.Prompt);
            Assert.Null(hidden.Action.Choice.Options);
            view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
            if (mode == "cancel")
            {
                var pending = await blue.View(v => v.Action.Choice?.Options is not null, token);
                var option = pending.Action.Choice!.Options!.Single(o => o.Id != "@skip");
                var cancelled = await blue.Apply(Choose(pending, option.Id), token);
                view = await red.View(v => v.Seq == cancelled.Seq && v.Action.Choice is null, token);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode is "skip" or "wrong" ? 2 : 1, view.Zones.Single(z => z.Id == hand).Cards.Length);
        Assert.Equal(2, view.Action.ActionsLeft);
        static ActionOptionView? Option(TableView v) =>
            v.Action.Available.SingleOrDefault(o => o.Type == "effect.activate" && o.Enabled);
        var use = new { type = "effect.activate", effectId = Option(view)!.Id };
        var first = await red.Apply(use, token);
        Assert.Equal(mode == "free" ? 2 : 1, first.Action.ActionsLeft);
        if (mode is not ("default" or "printed"))
        {
            Assert.Null(Option(first));
            Assert.False((await red.Do(use, token)).Ok);
            return;
        }

        await red.Apply(new { type = "activation.setActions", actionsLeft = 2 }, token);
        var second = await red.Apply(use, token);
        Assert.Equal(2, second.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(1, second.Action.ActionsLeft);
        Assert.Null(Option(second));
        Assert.False((await red.Do(use, token)).Ok);
        Assert.NotNull(Option(await red.Apply(new { type = "undo" }, token)));
        await red.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "round.statusDone" }, token);
        var next = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        await red.Apply(Choose(next, "@skip"), token);
        Assert.Null(Option(await red.Apply(use, token)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public async Task PaidSpecialActionDefaultsToOncePerActivationAndHonorsExplicitLimit(int? limit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ability = Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Mode = "activated", Cost = new("action", 1),
            Limits = limit is null ? null : new(PerActivation: limit)
        };
        var room = await Create(http, token, [ability]);
        await using var player = new TableSession(app);
        await player.Join(room, "巡查队", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var activation = new { type = "activation.start", groupId = group.Id };
        var started = await player.Apply(activation, token);
        static ActionOptionView? Option(TableView view) =>
            view.Action.Available.SingleOrDefault(item => item.Type == "effect.activate" && item.Enabled);
        var use = new { type = "effect.activate", effectId = Option(started)!.Id };
        var used = await player.Apply(use, token);
        Assert.Equal(1, used.Action.ActionsLeft);
        Assert.Equal(limit == 2, Option(used) is not null);
        if (limit is null)
            Assert.False((await player.Do(use, token)).Ok);
        else
            Assert.Equal(2, (await player.Apply(use, token)).Trackers.Single(t => t.Id == "vp-p1").Value);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.NotNull(Option(undone));
        await player.Apply(use, token);
        if (limit is null)
            await player.Apply(new { type = "activation.end" }, token);
        await player.Apply(new { type = "round.statusDone" }, token);
        Assert.NotNull(Option(await player.Apply(activation, token)));
    }

    [Fact]
    public async Task MissionAbilityUsesTheActivatingFiguresCostsAndLimit()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("light-signal", "scenario", "supplies", RuleTiming.EffectActivate,
            """{"type":"changeMarker","markerId":"lit","delta":1,"target":{"kind":"context","selector":"source.figure"}}""") with
        {
            Mode = "activated",
            Source = new("scenario", "supplies") { ActivationActor = true },
            Cost = new("marker", 1) { Marker = new("charge", Figure: "source.figure"), Strain = 1 },
            Limits = new(PerActivation: 1)
        };
        var package = demo with
        {
            Effects = [effect],
            Units = demo.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var illegal = effect with { Mode = "triggered", Timing = [RuleTiming.ActivationStart] };
        Assert.Contains("source.activationActor",
            Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with { Effects = [illegal] })).Message);
        illegal = effect with { Source = new("unit", Enemy) { ActivationActor = true } };
        Assert.Contains("source.activationActor",
            Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with { Effects = [illegal] })).Message);

        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board;
        var first = NoticeFigure("signaler", "signaler-group", "p2", Enemy, 0, 0);
        var second = NoticeFigure("partner", "partner-group", "p2", Enemy, 1, 0);
        board.Figures.AddRange([first, second with { Markers = [new("charge", "充能", 2)] }]);
        foreach (var figure in board.Figures)
            board.Groups.Add(new(figure.GroupId, figure.Owner, figure.UnitDefId, figure.Label, false, [figure.Id]));

        FigureView Read(string id) => board.Figures.Single(figure => figure.Id == id);
        void Put(FigureView figure) => board.Figures[board.Figures.FindIndex(item => item.Id == figure.Id)] = figure;
        void Begin(FigureView figure, string activationId) =>
            board.Activation = new(figure.GroupId, figure.Owner, figure.Id, 2, []) { Id = activationId };
        ActionOptionView[] Options(string seat = "p2") => EffectRuntime.Options(room, seat,
            new(board.Phase, "p2", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();
        void Use(string id)
        {
            var rules = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), new(RoomState.NewId()));
            EffectRuntime.Activate(rules, id);
            rules.Drain();
        }

        Assert.Empty(Options());
        Begin(first, "first-signal");
        Assert.Empty(Options()); // 另一枚棋子的充能不能替当前棋子付款。
        Assert.Throws<OperationError>(() => Use(effect.Id));
        Put(first with { Markers = [new("charge", "充能", 2)], Strain = 4 });
        Assert.Empty(Options());
        Assert.Throws<OperationError>(() => Use(effect.Id));
        Put(Read(first.Id) with { Strain = 0 });
        Read(first.Id).Flags["incapacitated"] = true;
        Assert.Empty(Options());
        Read(first.Id).Flags.Remove("incapacitated");
        Assert.Empty(Options("p1"));

        var firstOption = Assert.Single(Options());
        Use(firstOption.Id);
        Assert.Equal(1, Read(first.Id).Strain);
        Assert.Equal(1, Read(first.Id).Markers!.Single(marker => marker.Id == "charge").Count);
        Assert.Equal(1, Read(first.Id).Markers!.Single(marker => marker.Id == "lit").Count);
        Assert.Equal(2, Read(second.Id).Markers!.Single().Count);
        Assert.Equal(2, board.Activation!.ActionsLeft);
        Assert.Empty(Options());
        Assert.Throws<OperationError>(() => Use(firstOption.Id));

        Begin(second, "partner-signal");
        var secondOption = Assert.Single(Options());
        Assert.NotEqual(firstOption.Id, secondOption.Id);
        Assert.Throws<OperationError>(() => Use(firstOption.Id));
        Use(secondOption.Id);
        Assert.Equal(1, Read(second.Id).Strain);

        Begin(first, "next-signal");
        Assert.Equal(firstOption.Id, Assert.Single(Options()).Id);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(3, 0)]
    public async Task DistanceBoundsFilterFriendlyTargetsBeforeApplyingTheEffect(int? maximum, int expectedBeyond)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("distant-allies", "unit", Unit, RuleTiming.EffectActivate,
            $$$"""
            {"type":"forEachTarget","target":{"kind":"ally","objectKind":"figure","minRange":3,
               "range":{{{JsonSerializer.Serialize(maximum)}}},"lineOfSight":true,"ignoreFigures":true},
             "limit":8,"operations":[{"type":"damage","amount":1,"target":{"kind":"context","selector":"iteration.target"}}]}
            """) with { Mode = "activated", Cost = new("action", 1),
                Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) } };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var near = await Place(red, "p1", 2, 1, token);
        var atLimit = await Place(red, "p1", 4, 1, token);
        var beyond = await Place(red, "p1", 5, 1, token);
        var started = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var action = Assert.Single(started.Action.Available, option => option.Type == "effect.activate");
        var used = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        int Damage(GroupView group) => used.Figures.Single(figure => figure.Id == group.FigureIds[0]).Damage;
        Assert.Equal(0, Damage(near));
        Assert.Equal(1, Damage(atLimit));
        Assert.Equal(expectedBeyond, Damage(beyond));
    }

    [Fact]
    public async Task ActivatedEffectRequiresAnAdjacentFaceUpTokenOfAnAllowedDefinition()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("read-panel", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"draw","deck":"p1-deck","count":1,"visibility":"owner"}""") with
        {
            Mode = "activated",
            Cost = new("action", 1),
            Conditions = new("hasTargets")
            {
                Target = new("adjacent") { ObjectKind = "token", TokenDefIds = ["practice-panel", "practice-relay"] }
            }
        };
        var room = await Create(http, token, [effect], package => package with
        {
            Tokens = [.. package.Tokens, new("practice-panel", "演习控制台", null, null),
                new("practice-relay", "演习中继台", null, null), new("practice-crate", "演习箱", null, null)]
        });
        await using var red = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        await red.Apply(new { type = "token.place", defId = "practice-panel", x = 5, y = 5 }, token);
        await red.Apply(new { type = "token.place", defId = "practice-crate", x = 2, y = 1 }, token);
        var hidden = await red.Apply(new { type = "token.place", defId = "practice-relay", x = 1, y = 2, faceUp = false }, token);
        var relay = hidden.Tokens.Single(item => item.X == 1 && item.Y == 2);

        var started = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.DoesNotContain(started.Action.Available, option => option.Type == "effect.activate");

        var revealed = await red.Apply(new { type = "token.flip", tokenId = relay.Id }, token);
        var action = Assert.Single(revealed.Action.Available, option => option.Type == "effect.activate");
        var used = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        Assert.Equal(1, used.Action.ActionsLeft);
        Assert.Empty(used.Zones.Single(zone => zone.Id == "p1-deck").Cards);
        var drawn = Assert.Single(used.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Equal("p1-card-01", drawn.DefId);
    }

    [Fact]
    public async Task ActivatedDrawRequiresCardsInTheSourcesDeck()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("draw-orders", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"draw","deck":"source.deck","count":1,"visibility":"owner"}""") with
        {
            Mode = "activated",
            Cost = new("action", 1),
            Conditions = new("compare")
            {
                Ref = "source.drawableCards",
                Operator = "gt",
                Value = JsonSerializer.SerializeToElement(0)
            }
        };
        var room = await Create(http, token, [effect]);
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "巡逻队", "p1", token);
        await opponent.Join(room, "守备队", "p2", token);
        var group = await Place(player, "p1", 1, 1, token);
        await opponent.Apply(new { type = "card.add", zoneId = "p2-deck", defId = "p2-card-01" }, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.DoesNotContain(started.Action.Available, option => option.Type == "effect.activate");
        Assert.Equal(2, started.Action.ActionsLeft);

        var ready = await player.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        var action = Assert.Single(ready.Action.Available, option => option.Type == "effect.activate");
        var drawn = await player.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        Assert.Equal("p1-card-01", Assert.Single(drawn.Zones.Single(zone => zone.Id == "p1-hand").Cards).DefId);
        Assert.Equal(1, drawn.Zones.Single(zone => zone.Id == "p2-deck").Count);
        Assert.Equal(1, drawn.Action.ActionsLeft);
        Assert.DoesNotContain(drawn.Action.Available, option => option.Type == "effect.activate");
    }

    [Fact]
    public async Task DropAttackableMarkersInDistinctSpacesAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("placement", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"placeToken","tokenDefId":"practice-crate","count":2,"optional":true,
             "destination":{"kind":"playerChoice","objectKind":"space","range":1},
             "health":{"ref":"threat-level"},"terrain":"~"}
            """);
        var room = await Create(http, token, [effect], package => package with
        {
            Tokens = [.. package.Tokens, new("practice-crate", "演习箱", null, null)
            {
                Attackable = new(1) { Defense = new() { Block = 1 } }
            }],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Attack = new("ranged", ["strike"]) } : unit)
                .ToArray(),
            Dice = package.Dice.Select(die => die.Id == "strike"
                ? die with { Faces = Enumerable.Repeat(new DieFace(3, 0, 5, 0, 0, 0, null), 6).ToArray() } : die).ToArray()
        }, mode: "campaign");
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await red.Apply(new { type = "tracker.set", trackerId = "threat-level", value = 4 }, token);
        var actor = await Place(red, "p1", 1, 1, token);
        var first = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.DoesNotContain(first.Action.Choice!.Options!, option => option.Id == "cell:4:4");
        Assert.Contains(first.Action.Choice.Options!, option => option.Id == "cell:1:1");

        var second = await red.Apply(Choose(first, "cell:1:1"), token);
        Assert.DoesNotContain(second.Tokens, item => item.DefId == "practice-crate");
        Assert.DoesNotContain(second.Action.Choice!.Options!, option => option.Id == "cell:1:1");
        Assert.Contains(second.Action.Choice.Options!, option => option.Id == "cell:1:2");
        Assert.Contains(second.Action.Choice.Options!, option => option.Id == "@skip");

        var placed = await red.Apply(Choose(second, "cell:1:2"), token);
        var markers = placed.Tokens.Where(item => item.DefId == "practice-crate").ToArray();
        Assert.Equal(new[] { (1, 1), (1, 2) }, markers.Select(item => (item.X, item.Y)));
        Assert.NotEqual(markers[0].Id, markers[1].Id);
        Assert.All(markers, item =>
        {
            Assert.True(item.FaceUp);
            Assert.Equal(4, item.Health);
            Assert.Equal(0, item.Damage);
            Assert.Equal("~", item.Terrain);
        });
        var reach = await red.Invoke<ReachView>("QueryReach", [actor.FigureIds[0], 1], token);
        Assert.DoesNotContain(reach.Cells, item => item is { X: 1, Y: 2 });
        var attacked = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "token", id = markers[1].Id }
        }, token);
        Assert.Equal(1, Assert.Single(attacked.Rolls).Tally!.Block);
        Assert.Equal(2, attacked.Tokens.Single(item => item.Id == markers[1].Id).Damage);
        Assert.Equal(0, attacked.Tokens.Single(item => item.Id == markers[0].Id).Damage);
        await red.Apply(new { type = "undo" }, token);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(undone.Tokens, item => item.DefId == "practice-crate");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpreadMarkersUsesDistinctSourcesAndUnoccupiedDestinations(bool finishEarly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("spread-markers", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"placeToken","tokenDefId":"practice-beacon","count":3,"optional":true,"allowOccupied":false,
             "source":{"kind":"playerChoice","objectKind":"token","tokenDefIds":["practice-beacon"]},
             "destination":{"kind":"adjacent","objectKind":"space"}}
            """);
        var room = await Create(http, token, [effect], package => package with
        {
            Maps = [package.Maps[0] with
            {
                Width = 6, Height = 3, Terrain = ["....._", "....._", "_____."],
                Edges = [new("v:3,0", "wall", false), new("h:4,2", "wall", false), new("v:5,1", "wall", false)]
            }],
            Scenarios = package.Scenarios.Select(scenario => scenario with { Tokens = [], Zones = [] }).ToArray(),
            Tokens = [.. package.Tokens, new("practice-beacon", "演习信标", null, null)],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Size = new(2, 1) } : unit).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        foreach (var (x, y) in new[] { (0, 0), (2, 0), (5, 2) })
            await red.Apply(new { type = "token.place", defId = "practice-beacon", x, y }, token);
        var setup = await red.Apply(new { type = "token.place", label = "演习旗", x = 1, y = 0 }, token);
        var firstSource = setup.Tokens.Single(item => item is { DefId: "practice-beacon", X: 0, Y: 0 }).Id;
        var secondSource = setup.Tokens.Single(item => item is { DefId: "practice-beacon", X: 2, Y: 0 }).Id;

        var pickSource = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.Equal(new[] { firstSource, secondSource, "@skip" }.Order(),
            pickSource.Action.Choice!.Options!.Select(option => option.Id).Order());
        var pickCell = await red.Apply(Choose(pickSource, firstSource), token);
        Assert.Equal(new[] { "cell:0:1", "cell:1:0" }, pickCell.Action.Choice!.Options!.Select(option => option.Id));

        var nextSource = await red.Apply(Choose(pickCell, "cell:1:0"), token);
        Assert.Equal(setup.Tokens, nextSource.Tokens);
        Assert.Equal(new[] { secondSource, "@skip" }, nextSource.Action.Choice!.Options!.Select(option => option.Id));
        var placed = await red.Apply(Choose(nextSource, finishEarly ? "@skip" : secondSource), token);
        Assert.Null(placed.Action.Choice);
        Assert.Equal(finishEarly ? new[] { (1, 0) } : new[] { (1, 0), (3, 1) },
            placed.Tokens.Where(item => setup.Tokens.All(original => original.Id != item.Id))
                .Select(item => (item.X, item.Y)));

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(setup.Tokens, undone.Tokens);
    }

    [Fact]
    public async Task PushOffersOnlyConstrainedReachableSpacesAndResumesWithTheChosenPath()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("push", "unit", Unit, RuleTiming.ActivationStart,
                """
                {"type":"move","target":{"kind":"enemy","objectKind":"figure","range":1},"mode":"push","points":2,
                 "destination":{"kind":"playerChoice","objectKind":"space","anchor":"source.figure","range":2}}
                """),
            Reward("enter-space", "scenario", "supplies", "p1", "演习棋子进格")
                with { Timing = [RuleTiming.FigureEnterSpace],
                    Conditions = new("compare") { Ref = "movement.mode", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement("push") } },
            Effect("destroy-on-entry", "scenario", "supplies", RuleTiming.FigureEnterSpace, """
                {"type":"destroyToken","target":{"kind":"range","objectKind":"token",
                 "anchor":"movement.enteredSpaces","range":0}}
                """) with { Conditions = new("compare") { Ref = "movement.mode", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("push") } }
        ], package => package with
        {
            Tokens = [.. package.Tokens, new("practice-crate", "演习箱", null, null)],
            Scenarios = package.Scenarios.Select(scenario => scenario.Id == "supplies"
                ? scenario with { Tokens = [.. scenario.Tokens, new("practice-crate", 5, 1)] } : scenario).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 3, 0, token);
        var target = (await Place(red, "p2", 3, 1, token)).FigureIds[0];
        await Place(red, "p2", 4, 1, token);
        var before = await red.Apply(new { type = "figure.adjust", figureId = target, conditionsAdd = new[] { "stun" } },
            token);

        var chooseFigure = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var paused = await red.Apply(Choose(chooseFigure, target), token);
        var options = paused.Action.Choice!.Options!.Select(option => option.Id).ToArray();
        Assert.Contains("cell:5:1", options);
        Assert.DoesNotContain("cell:4:1", options);
        Assert.DoesNotContain("cell:3:1", options);
        Assert.DoesNotContain("cell:3:3", options);
        Assert.DoesNotContain("cell:0:1", options);

        await using var restored = new TableSession(app, red.PlayerId);
        var pending = await restored.Connect(room, "红方", token);
        Assert.Equal(paused.Action.Choice.Id, pending.Action.Choice!.Id);
        var moved = await restored.Apply(Choose(pending, "cell:5:1"), token);
        Assert.Null(moved.Action.Choice);
        var pushed = Assert.Single(moved.Figures, figure => figure.Id == target);
        Assert.Equal((5, 1), (pushed.X, pushed.Y));
        Assert.Contains("stun", pushed.Conditions);
        Assert.Equal(0, moved.Action.MovementPoints);
        Assert.Equal(2, moved.Action.ActionsLeft);
        var initialScore = before.Trackers.Single(item => item.Id == "vp-p1").Value;
        Assert.Equal(initialScore + 2, moved.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.DoesNotContain(moved.Tokens, token => token.DefId == "practice-crate");

        var undone = await restored.Apply(new { type = "undo" }, token);
        var reset = Assert.Single(undone.Figures, figure => figure.Id == target);
        Assert.Equal((3, 1), (reset.X, reset.Y));
        Assert.Equal(initialScore, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Contains(undone.Tokens, token => token.DefId == "practice-crate");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task ExactSpacesPicksTheWholeRouteBeforeMoving(bool stunned, bool hasLanding)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var move = Effect("advance", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"move","target":{"kind":"self"},"mode":"exactSpaces","points":2,
             "destination":{"kind":"playerChoice","objectKind":"space","range":1,"anchor":"cell:4:1"}}
            """);
        var entered = Reward("step", "scenario", "supplies", "p1", "演习棋子进格")
            with { Timing = [RuleTiming.FigureEnterSpace] };
        var room = await Create(http, token, [move, entered], package =>
        {
            var map = package.Maps[0];
            var terrain = Enumerable.Repeat(new string('x', map.Width), map.Height).ToArray();
            terrain[1] = (hasLanding ? "x.~.." : "x.~x.") + terrain[1][5..];
            return package with
            {
                Maps = [map with { Terrain = terrain, Edges = [] }, .. package.Maps.Skip(1)],
                Conditions = [.. package.Conditions, new("stun", "眩晕", "#8866aa")],
                Units = package.Units.Select(unit => unit with { Figures = 1 }).ToArray()
            };
        });
        await using var player = new TableSession(app);
        await player.Join(room, "运输队", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var actor = group.FigureIds[0];
        await Place(player, "p2", 2, 1, token);
        if (stunned)
            await player.Apply(new { type = "figure.adjust", figureId = actor, conditionsAdd = new[] { "stun" } }, token);

        var view = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (stunned || !hasLanding)
        {
            Assert.Null(view.Action.Choice);
            Assert.Equal(1, view.Figures.Single(figure => figure.Id == actor).X);
            return;
        }

        Assert.Equal("cell:2:1", Assert.Single(view.Action.Choice!.Options!).Id);
        view = await player.Apply(Choose(view, "cell:2:1"), token);
        Assert.Equal(1, view.Figures.Single(figure => figure.Id == actor).X);
        Assert.Equal("cell:3:1", Assert.Single(view.Action.Choice!.Options!).Id);
        view = await player.Apply(Choose(view, "cell:3:1"), token);

        Assert.Null(view.Action.Choice);
        Assert.Equal(3, view.Figures.Single(figure => figure.Id == actor).X);
        Assert.Equal(2, view.Trackers.Single(item => item.Id == "vp-p1").Value);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Figures.Single(figure => figure.Id == actor).X);
    }

    [Fact]
    public async Task ChoosePathLetsThePlayerCrossAFigureAndStopEarly()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var move = Effect("advance", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces","points":4,"choosePath":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """);
        var entered = Reward("step", "scenario", "supplies", "p1", "演习棋子进格")
            with { Timing = [RuleTiming.FigureEnterSpace] };
        var room = await Create(http, token, [move, entered], package =>
        {
            var map = package.Maps[0];
            var terrain = Enumerable.Repeat(new string('x', map.Width), map.Height).ToArray();
            // 上面一行也能绕过去，只选终点时最短路线不一定经过棋子。
            terrain[0] = "x.....x" + terrain[0][7..];
            terrain[1] = "x.....x" + terrain[1][7..];
            return package with
            {
                Maps = [map with { Terrain = terrain, Edges = [] }, .. package.Maps.Skip(1)],
                Units = package.Units.Select(unit => unit with { Figures = 1 }).ToArray()
            };
        });
        await using var player = new TableSession(app);
        await player.Join(room, "运输队", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var actor = group.FigureIds[0];
        await Place(player, "p2", 2, 1, token);

        var view = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Contains("@skip", view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "cell:2:1"), token);
        // 棋子占着的格不能停，只能继续走。
        Assert.DoesNotContain("finish", view.Action.Choice!.Options!.Select(option => option.Id));
        Assert.Equal(1, view.Figures.Single(figure => figure.Id == actor).X);
        view = await player.Apply(Choose(view, "cell:3:1"), token);
        Assert.Contains("cell:2:1", view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "cell:4:1"), token);
        // 剩最后一步，不能再走进占着的格。
        Assert.Equal(["cell:3:0", "cell:4:0", "cell:5:0", "cell:3:1", "cell:5:1", "finish"],
            view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "finish"), token);

        Assert.Null(view.Action.Choice);
        Assert.Equal((4, 1), (view.Figures.Single(figure => figure.Id == actor).X, view.Figures.Single(figure => figure.Id == actor).Y));
        Assert.Equal(3, view.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("cell:3:1", false, false, true)]
    [InlineData("cell:3:1", false, true, false)]
    [InlineData("@skip", false, false, false)]
    [InlineData(null, true, false, false)]
    public async Task VoluntarySpacesMoveUsesLegalStepsBeforeOfferingAnOptionalMeleeAttack(
        string? destination, bool stunned, bool stopOnEntry, bool attacks)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var movement = Effect("advance", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"sequence","operations":[
                {"type":"extraMovement","target":{"kind":"self"},"points":1},
                {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces",
                 "destination":{"kind":"playerChoice","objectKind":"space"}},
                {"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","weapon":"melee"}]}
            """);
        var entered = stopOnEntry
            ? Effect("stall", "scenario", "supplies", RuleTiming.FigureEnterSpace,
                """{"type":"applyCondition","conditionId":"stun","target":{"kind":"context","selector":"movement.figure"}}""")
            : Reward("step", "scenario", "supplies", "p1", "演习棋子进格")
                with { Timing = [RuleTiming.FigureEnterSpace] };
        var room = await Create(http, token, [movement, entered], package =>
        {
            var map = package.Maps[0];
            var terrain = Enumerable.Repeat(new string('x', map.Width), map.Height).ToArray();
            terrain[1] = "x.~..." + terrain[1][6..];
            return package with
            {
                Maps = [map with { Terrain = terrain, Edges = [new("v:5,1", "door", false)] }, .. package.Maps.Skip(1)],
                Conditions = [.. package.Conditions, new("stun", "眩晕", "#8866aa")],
                Units = package.Units.Select(unit =>
                    unit.Id == Unit ? unit with { Figures = 1, Speed = 2, Attack = new("melee", ["strike"]) }
                    : unit.Id == Enemy ? unit with { Figures = 1 } : unit).ToArray()
            };
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app, Guid.NewGuid().ToString());
        await player.Join(room, "运输队", "p1", token);
        await opponent.Join(room, "守卫", "p2", token);
        var group = await Place(player, "p1", 1, 1, token);
        var actor = group.FigureIds[0];
        await Place(opponent, "p2", 2, 1, token);
        var guard = (await Place(opponent, "p2", 4, 1, token)).FigureIds[0];
        if (stunned)
            await player.Apply(new { type = "figure.adjust", figureId = actor, conditionsAdd = new[] { "stun" } }, token);

        var view = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var sequence = view.Seq;
        await using var restored = new TableSession(app, player.PlayerId);
        var current = player;
        if (destination is not null)
        {
            Assert.Equal("effect", view.Action.Choice?.Kind);
            Assert.Equal(new[] { "cell:3:1", "@skip" }, view.Action.Choice!.Options!.Select(option => option.Id));
            var pending = await restored.Connect(room, "运输队", token);
            Assert.Equal(view.Action.Choice.Id, pending.Action.Choice!.Id);
            current = restored;
            view = await current.Apply(Choose(pending, destination), token);
        }

        var moved = destination == "cell:3:1";
        Assert.Equal(moved ? 3 : 1, Position(view).X);
        if (attacks)
        {
            Assert.Equal("action.inserted", view.Action.Choice?.Kind);
            view = await current.Apply(Choose(view, "attack"), token);
            for (var step = 0; view.Action.Choice is { } choice && step < 8; step++)
            {
                var option = choice.Options!.FirstOrDefault(item => item.Id == guard) ?? choice.Options!.Last();
                view = await current.Apply(Choose(view, option.Id), token);
            }
            var attack = Assert.Single(view.Rolls, roll => roll.AttackerFigureId == actor);
            Assert.True(attack.Applied);
            Assert.False(attack.Measure!.Ranged);
        }
        else if (destination == "@skip")
        {
            Assert.Equal("action.inserted", view.Action.Choice?.Kind);
            view = await current.Apply(Choose(view, "pass"), token);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(2, view.Activation!.ActionsLeft);
        Assert.Equal(1, view.Action.MovementPoints);
        Assert.Equal(sequence, view.Seq);
        Assert.Equal(stunned || stopOnEntry, Position(view).Conditions.Contains("stun"));
        Assert.Equal(moved && !stopOnEntry ? 2 : 0, view.Trackers.Single(item => item.Id == "vp-p1").Value);

        var undone = await current.Apply(new { type = "undo" }, token);
        Assert.Equal(1, Position(undone).X);
        Assert.Null(undone.Activation);
        Assert.Empty(undone.Rolls);

        FigureView Position(TableView table) => table.Figures.Single(figure => figure.Id == actor);
    }

    [Fact]
    public async Task ReadyCardCanDirectlyResetItsExhaustedSourceCard()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("ready-source", "card", "p1-card-01", RuleTiming.AttackAfter,
            """{"type":"readyCard","card":"source.card"}""");
        var room = TestRoom(package with { Effects = [effect] });
        var sourceCard = new CardView("source-instance", "p1-card-01", true, true);
        room.Board.Zones.Single(zone => zone.Id == "p1-play").Cards.Add(sourceCard);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("ready-source"));
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习牌", "p1", CardId: sourceCard.Id);
        var state = new EffectContinuation(source, new(RuleTiming.AttackAfter, "attack", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.False(room.Board.Zones.Single(zone => zone.Id == "p1-play")
            .Cards.Single(card => card.Id == sourceCard.Id).Exhausted);
    }

    [Fact]
    public async Task ExhaustOffersOnlyVisibleReadyCardsMatchingTheCost()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("choose-card", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"exhaust","zone":"p1-play","cost":0,"chooser":"p1"}""");
        var room = TestRoom(package with { Effects = [effect] });
        var playIndex = room.Board.Zones.FindIndex(zone => zone.Id == "p1-play");
        room.Board.Zones[playIndex] = room.Board.Zones[playIndex] with { Visibility = "owner" };
        room.Board.Zones[playIndex].Cards.AddRange([
            new("candidate", "p1-card-01", true, false),
            new("wrong-cost", "p1-card-02", true, false),
            new("already-exhausted", "p1-card-03", true, true),
            new("supply", "p1-card-01", true, false) { Supply = true },
            new("hidden", "p1-card-01", false, false) { SecretOwner = "p2" },
            new("task-used", "p1-card-01", true, false),
            new("disabled", "p1-card-01", true, false) { Disabled = true }
        ]);
        room.Board.Interaction.ExhaustedCardIds.Add("task-used");
        var batch = new RuleBatch("choose-card");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1");
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "choose-card", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.Equal(["candidate"], batch.Choice!.Options!.Select(option => option.Id));
        Assert.Equal("横置哪张牌？", batch.Choice.Prompt);
    }

    [Fact]
    public async Task ExhaustUsesCurrentStoryPreparationAndOnlyRunsFollowUpOnSelection()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var side = new StorySide("演习方", null, null, null, null);
        var book = new Storybook("practice", "演习", null, new("演习", null), new(side, side), null, [], null, null)
        {
            Preparation = new([
                new("class", "commanderClass", "xp", ["p1-card-01"], null, null, ["p1-card-01"]),
                new("agenda", "agenda", "influence", ["p1-card-02"], null, null, null)
            ], null, null, new(0, 0, 0, 0), null)
        };
        var otherBook = book with
        {
            Id = "other-practice",
            Preparation = book.Preparation with
            {
                Decks = [new("other-class", "commanderClass", "xp", ["p1-card-03"], null, null, ["p1-card-03"])]
            }
        };
        var effect = Effect("choose-class", "scenario", "supplies", RuleTiming.RoundStart, """
            {"type":"exhaust","zone":"p1-play","deckKind":"commanderClass","chooser":"p2","optional":true,
             "onSuccess":[{"type":"exhaust","card":"reward","forTask":true}]}
            """);
        var room = TestRoom(package with { Storybooks = [book, otherBook], Effects = [effect] }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "supplies", 1) } };
        var play = room.Board.Zones.Single(zone => zone.Id == "p1-play");
        play.Cards.AddRange([
            new("candidate", "p1-card-01", true, false),
            new("agenda", "p1-card-02", true, false),
            new("other-class", "p1-card-03", true, false),
            new("hidden", "p1-card-01", false, false) { SecretOwner = "p1" }
        ]);
        room.Board.Zones.Single(zone => zone.Id == "p2-play").Cards.Add(new("reward", "p1-card-03", true, false));
        var source = new ActiveEffect(effect.Id, RuleHookScope.P2, 0, effect, "演习效果", "p2");

        RuleBatch StartChoice()
        {
            var batch = new RuleBatch("choose-class");
            var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
            var state = new EffectContinuation(source, new(RuleTiming.RoundStart, "choose-class", null), new(Values: []));
            state.Steps.Add(new(effect.Operations[0], null));
            new EffectExecution(rules, state).Continue();
            return batch;
        }

        void Resolve(RuleBatch batch, string selected)
        {
            var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
            rules.Resolve(selected);
        }

        var optional = StartChoice();
        Assert.Equal("p2", optional.Choice!.Seat);
        Assert.Equal(["candidate", EffectRuntime.Skip], optional.Choice.Options!.Select(option => option.Id));
        Resolve(optional, EffectRuntime.Skip);
        Assert.DoesNotContain(play.Cards, card => card.Exhausted);
        Assert.Empty(room.Board.Interaction.ExhaustedCardIds);

        Resolve(StartChoice(), "candidate");
        Assert.Equal(["candidate"], play.Cards.Where(card => card.Exhausted).Select(card => card.Id));
        Assert.Equal(["reward"], room.Board.Interaction.ExhaustedCardIds);
        room.Board.Interaction.ExhaustedCardIds.Clear();
        Assert.Null(StartChoice().Choice);
        Assert.Empty(room.Board.Interaction.ExhaustedCardIds);
    }

    [Theory]
    [InlineData("otherGroup")]
    [InlineData("spent")]
    [InlineData("suppressed")]
    [InlineData("noTarget")]
    [InlineData("one")]
    [InlineData("both")]
    [InlineData("labels")]
    public async Task GroupEndOrdersOnlyUsableUnitActivations(string scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var limit = scenario == "suppressed" ? "suppressGroupKey" : "oncePerRoundKey";
        EffectDef Relay(string id, string unit) => Effect(id, "unit", unit, RuleTiming.ActivationGroupEnd,
            $$"""
            {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup","relation":"ally"},
             "optional":true,"{{limit}}":"relay","maxCost":4}
            """) with { OrderBy = "controller" };
        var effects = new List<EffectDef> { Relay("relay", scenario == "labels" ? "leader" : Unit) };
        if (scenario == "both")
            effects.Add(Relay("support", Unit));
        var room = await Create(http, token, [.. effects], demo =>
        {
            var unit = demo.Units.Single(u => u.Id == Unit) with
            {
                Name = "巡逻队", Figures = 1, Cost = scenario == "noTarget" ? 5 : 4
            };
            return demo with
            {
                Units = [.. demo.Units.Select(u => u.Id == Unit ? unit : u),
                    unit with { Id = "leader", Name = "队长" }]
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var first = await Place(red, "p1", 1, 1, token);
        var second = await Place(red, "p1", 2, 1, token);
        var leader = (await red.Apply(new { type = "group.create", unitDefId = "leader", owner = "p1" }, token)).Groups[^1];
        await red.Apply(new { type = "figure.move", figureId = leader.FigureIds[0], x = 3, y = 1 }, token);
        var enemy = await Place(blue, "p2", 4, 1, token);
        var source = scenario is "otherGroup" or "labels" ? leader : first;
        await red.Apply(new { type = "activation.start", groupId = source.Id }, token);
        var end = await red.Apply(new { type = "activation.end" }, token);

        if (scenario == "both")
        {
            Assert.Equal("先结算哪项效果？", end.Action.Choice?.Prompt);
            Assert.Equal(["0", "1"], end.Action.Choice!.Options!.Select(o => o.Id));
            end = await red.Apply(Choose(end, "1"), token);
        }
        if (scenario is not ("otherGroup" or "noTarget"))
        {
            Assert.Equal("立即激活哪个部署组？", end.Action.Choice?.Prompt);
            var options = end.Action.Choice!.Options!;
            if (scenario == "labels")
            {
                Assert.Equal("巡逻队（第 1 组）", options.Single(o => o.Id == first.Id).Label);
                Assert.Equal("巡逻队（第 2 组）", options.Single(o => o.Id == second.Id).Label);
            }
            else
                Assert.Equal("队长", options.Single(o => o.Id == leader.Id).Label);
            var inserted = await red.Apply(Choose(end, second.Id), token);
            Assert.Equal(second.Id, inserted.Activation?.GroupId);
            if (scenario is not ("spent" or "suppressed"))
                return;
            // 队长仍就绪，第二组只因共享次数已用或本组受限而不能再插入。
            end = await red.Apply(new { type = "activation.end" }, token);
        }
        Assert.Null(end.Action.Choice);
        var next = await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        Assert.Equal(enemy.Id, next.Activation?.GroupId);
    }

    [Theory]
    [InlineData("oncePerRoundKey")]
    [InlineData("suppressGroupKey")]
    public async Task GroupEndInsertsAnEntireFriendlyActivationBeforeHandingOver(string limit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string recipientUnit = "patrol";
        EffectDef Relay(string unit) => Effect("relay-" + unit, "unit", unit, RuleTiming.ActivationGroupEnd,
            $$"""
                {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup"},
                 "maxCost":4,"unitIds":["patrol"],"tagsAny":["guard"],"optional":true,"{{limit}}":"relay"}
                """);
        var room = await Create(http, token, [Relay(Unit), Relay(recipientUnit)], package =>
        {
            var original = package.Units.Single(unit => unit.Id == Unit);
            return package with
            {
                Units = [.. package.Units.Select(unit => unit.Id == Enemy ? unit with { Cost = 2, Notes = "guard" } : unit),
                    original with { Id = recipientUnit, Name = "巡逻队", Figures = 2, Notes = null, Cost = 4 },
                    original with { Id = "guard", Name = "警卫", Figures = 1, Notes = "guard", Cost = 3 },
                    original with { Id = "costly-guard", Name = "重装警卫", Figures = 1, Notes = "guard", Cost = 5 },
                    original with { Id = "scout", Name = "侦察兵", Figures = 1, Notes = "scout", Cost = 2 }]
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);

        async Task<GroupView> Deploy(string unit, params (int X, int Y)[] cells)
        {
            var created = await red.Apply(new { type = "group.create", unitDefId = unit, owner = "p1" }, token);
            var group = created.Groups[^1];
            for (var i = 0; i < cells.Length; i++)
                await red.Apply(new
                {
                    type = "figure.move", figureId = group.FigureIds[i], x = cells[i].X, y = cells[i].Y
                }, token);
            return group;
        }

        var source = await Place(red, "p1", 1, 1, token);
        var patrol = await Deploy(recipientUnit, (2, 1), (2, 2));
        var guard = await Deploy("guard", (3, 1));
        await Deploy("costly-guard", (3, 2));
        await Deploy("scout", (4, 1));
        var enemy = await Place(blue, "p2", 4, 2, token);
        await red.Apply(new { type = "activation.start", groupId = source.Id }, token);

        var ended = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal(new[] { patrol.Id, guard.Id, "@skip" }.Order(),
            ended.Action.Choice!.Options!.Select(option => option.Id).Order());
        await using var reconnected = new TableSession(app, red.PlayerId);
        var resumed = await reconnected.Connect(room, "红方", token);
        var inserted = await reconnected.Apply(Choose(resumed, patrol.Id), token);
        Assert.Equal(patrol.Id, inserted.Activation?.GroupId);
        Assert.Null(inserted.Activation?.FigureId);
        Assert.Equal(0, inserted.Action.ActionsLeft);
        Assert.Equal(patrol.FigureIds.Order(),
            Assert.Single(inserted.Action.Available, option => option.Type == "activation.figure").TargetIds!.Order());
        Assert.False((await blue.Do(new { type = "activation.figure", figureId = patrol.FigureIds[1] }, token)).Ok);
        Assert.False((await reconnected.Do(new { type = "activation.figure", figureId = guard.FigureIds[0] }, token)).Ok);
        Assert.True(inserted.Groups.Single(group => group.Id == source.Id).Activated);
        Assert.False(inserted.Groups.Single(group => group.Id == patrol.Id).Activated);

        var started = await reconnected.Apply(new { type = "activation.figure", figureId = patrol.FigureIds[1] }, token);
        Assert.Equal(patrol.FigureIds[1], started.Activation?.FigureId);
        Assert.Equal(2, started.Action.ActionsLeft);
        var waiting = await reconnected.Apply(new { type = "activation.end" }, token);
        Assert.Equal([patrol.FigureIds[1]], waiting.Activation!.DoneFigureIds);
        var next = await reconnected.Apply(new { type = "activation.figure", figureId = patrol.FigureIds[0] }, token);
        Assert.Equal(patrol.FigureIds[0], next.Activation?.FigureId);
        Assert.Equal(2, next.Action.ActionsLeft);
        var finished = await reconnected.Apply(new { type = "activation.end" }, token);
        Assert.Null(finished.Action.Choice);
        Assert.Null(finished.Activation);
        Assert.True(finished.Groups.Single(group => group.Id == patrol.Id).Activated);
        var opponentTurn = await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        Assert.Equal(enemy.Id, opponentTurn.Activation?.GroupId);
    }

    [Fact]
    public async Task RoundStartInsertsAnEntireFriendlyActivationBeforeRegularTurns()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("round-start-relay", "scenario", "supplies", RuleTiming.RoundStart, """
            {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup"},
             "unitIds":["p1-unit-1"],"optional":true,"oncePerRoundKey":"round-start-relay"}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);

        var first = await Place(red, "p1", 1, 1, token);
        var second = await Place(red, "p1", 2, 1, token);
        await Place(blue, "p2", 5, 1, token);

        var offered = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(2, offered.Round);
        Assert.Equal(new[] { first.Id, second.Id, "@skip" }.Order(),
            offered.Action.Choice!.Options!.Select(option => option.Id).Order());

        var started = await Resolve(offered, second.Id);
        Assert.Equal(second.Id, started.Activation?.GroupId);
        Assert.Equal(second.FigureIds[0], started.Activation?.FigureId);
        Assert.Equal(2, started.Action.ActionsLeft);
        Assert.False(started.Groups.Single(group => group.Id == second.Id).Activated);

        var next = await red.Apply(new { type = "activation.end" }, token);
        Assert.True(next.Groups.Single(group => group.Id == second.Id).Activated);
        Assert.Null(next.Activation);

        async Task<TableView> Resolve(TableView view, string optionId) => await red.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id,
            optionId, seq = view.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-1, true)]
    [InlineData(1, false)]
    public async Task ExchangeRequiresAnAffordableUsedGroupOnTheSameSide(int difference, bool eligible)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("exchange", "scenario", "supplies", RuleTiming.ActivationBeforeStart,
            """
            {"type":"choose","choiceId":"first","source":{"kind":"playerChoice","seat":"p1",
             "objectKind":"deploymentGroup","deploymentState":"readyForExchange"},"prompt":"选择待用组","required":true}
            """);
        var original = package.Units.Single(unit => unit.Id == Unit);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Units = [.. package.Units, original with { Id = "second-unit", Cost = original.Cost + difference }]
        });
        EffectValidation.Validate(room.Package, package.Dice.ToDictionary(die => die.Id));
        room.Board.Groups.AddRange([
            new("ready", "p1", Unit, "待用组", false, ["first"]),
            new("used", "p1", "second-unit", "已用组", true, ["second"]),
            new("empty", "p1", Unit, "离场组", true, []),
            new("enemy", "p2", Unit, "对方组", true, ["third"])
        ]);
        room.Board.Figures.AddRange([
            NoticeFigure("first", "ready", "p1", Unit, 1, 1),
            NoticeFigure("second", "used", "p1", "second-unit", 2, 1),
            NoticeFigure("third", "enemy", "p2", Unit, 3, 1)
        ]);
        var batch = new RuleBatch("exchange");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1");
        var state = new EffectContinuation(source, new(RuleTiming.ActivationBeforeStart, "exchange", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        if (eligible)
            Assert.Equal(["ready"], batch.Choice!.Options!.Select(option => option.Id));
        else
            Assert.Null(batch.Choice);
    }

    [Fact]
    public async Task ReadyGroupByFigureOnlyOffersNearbyUsedAlliesAndRestoresTheGroupOnUndo()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("signal", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"readyGroup","target":{"kind":"adjacent","objectKind":"figure","relation":"ally"}}""") with
        {
            Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
        };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var first = await Place(red, "p1", 2, 1, token);
        var second = await Place(red, "p1", 1, 2, token);
        var far = await Place(red, "p1", 4, 1, token);
        await Place(red, "p1", 2, 2, token);
        foreach (var group in new[] { first, second, far })
            await red.Apply(new { type = "group.setActivated", groupId = group.Id, activated = true }, token);
        var seen = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.Equal(new[] { first.FigureIds[0], second.FigureIds[0] }.Order(),
            seen.Action.Choice!.Options!.Select(option => option.Id).Order());
        var done = await red.Apply(Choose(seen, second.FigureIds[0]), token);
        Assert.False(done.Groups.Single(g => g.Id == second.Id).Activated);
        Assert.True(done.Groups.Single(g => g.Id == first.Id).Activated);
        Assert.True(done.Groups.Single(g => g.Id == far.Id).Activated);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.True(undo.Groups.Single(g => g.Id == second.Id).Activated);
    }

    [Fact]
    public async Task ReadyGroupOnlyOffersPublicUsedGroupsWithFiguresInPlay()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var target = new TargetSpec("playerChoice")
        {
            ObjectKind = "deploymentGroup",
            DeploymentState = "used",
            TagsAny = ["guard", "vehicle"],
            MaxDeploymentCostOf = "ready-group"
        };
        var effect = Effect("ready-group", "scenario", "supplies", RuleTiming.ActivationStart,
            """{"type":"readyGroup"}""") with { Target = target };
        var original = package.Units.Single(unit => unit.Id == Unit);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Units = [.. package.Units.Where(unit => unit.Id != Unit), original with { Notes = "guard" },
                original with { Id = "costly-unit", Notes = "vehicle", Cost = original.Cost + 1 },
                original with { Id = "other-unit", Notes = "scout" }]
        }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        room.Board.Story!.HeroGroups.Add("hero-group");
        room.Board.Story.UnrevealedReserveGroups.Add("hidden-group", ["hidden-figure"]);
        room.Board.Groups.AddRange([
            new("used-group", "p1", Unit, "演习部署组", true, ["used-figure"]),
            new("hidden-group", "p1", Unit, "演习部署组", true, ["hidden-figure"]),
            new("empty-group", "p1", Unit, "离场部署组", true, []),
            new("costly-group", "p1", "costly-unit", "高费用部署组", true, ["costly-figure"]),
            new("other-group", "p1", "other-unit", "另一部署组", true, ["other-figure"]),
            new("ready-group", "p1", Unit, "待用部署组", false, ["ready-figure"]),
            new("hero-group", "p2", Unit, "演习英雄组", true, ["hero-figure"]) { HeroId = "practice-hero" }
        ]);
        room.Board.Figures.AddRange([
            NoticeFigure("used-figure", "used-group", "p1", Unit, 1, 1),
            NoticeFigure("hidden-figure", "hidden-group", "p1", Unit, 1, 2),
            NoticeFigure("costly-figure", "costly-group", "p1", "costly-unit", 2, 2),
            NoticeFigure("other-figure", "other-group", "p1", "other-unit", 3, 2),
            NoticeFigure("ready-figure", "ready-group", "p1", Unit, 2, 1),
            NoticeFigure("hero-figure", "hero-group", "p2", Unit, 3, 1)
        ]);
        var batch = new RuleBatch("ready-group");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1");
        var state = new EffectContinuation(source, new(RuleTiming.ActivationStart, "ready-group", null), new(Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.Null(batch.Choice);
        Assert.False(room.Board.Groups.Single(group => group.Id == "used-group").Activated);
        Assert.True(room.Board.Groups.Single(group => group.Id == "hidden-group").Activated);
        var log = Assert.Single(rules.Logs, entry => entry.Type == "effect.execute");
        Assert.True(StoryVisibility.Allows(log.Audience, null));
        Assert.Contains("选择了「演习部署组」", log.Text);
    }

    [Theory]
    [InlineData("hero", 1, 2)]
    [InlineData("patrol", 2, 0)]
    public async Task ReadyGroupWithSpentTargetRecoversOneHeroTokenOrReadiesADeploymentCard(
        string selected, int heroUsed, int patrolUsed)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("ready-training-group", "scenario", "supplies", RuleTiming.ActivationEnd,
            """
            {"type":"readyGroup","target":{"kind":"playerChoice","objectKind":"deploymentGroup",
                                          "deploymentState":"spent","seat":"p2"}}
            """);
        var room = TestRoom(package with { Effects = [effect] }) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        room.Board.Story!.HeroGroups.UnionWith(["hero", "ready-hero"]);
        room.Board.Groups.AddRange([
            new("hero", "p2", Unit, "演习英雄", false, ["hero-figure"]) { ActivationTokens = 3, ActivationsUsed = 2 },
            new("ready-hero", "p2", Unit, "待用英雄", false, ["ready-figure"]) { ActivationTokens = 2 },
            new("patrol", "p2", Unit, "演习巡逻组", true, ["patrol-figure"]) { ActivationTokens = 2, ActivationsUsed = 2 }
        ]);
        room.Board.Figures.AddRange([
            NoticeFigure("hero-figure", "hero", "p2", Unit, 1, 1),
            NoticeFigure("ready-figure", "ready-hero", "p2", Unit, 2, 1),
            NoticeFigure("patrol-figure", "patrol", "p2", Unit, 3, 1)
        ]);
        PackageValidation.Validate(room.Package);

        var batch = new RuleBatch("ready-training-group");
        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), batch);
        var source = new ActiveEffect(effect.Id, RuleHookScope.P2, 0, effect, "演习效果", "p2");
        var continuation = new EffectContinuation(source, new(RuleTiming.ActivationEnd, "ready-group", null), new(Values: []));
        continuation.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, continuation).Continue();

        Assert.Equal(["hero", "patrol"], batch.Choice!.Options!.Select(option => option.Id));
        rules.Resolve(selected);
        rules.Drain();
        var hero = room.Board.Groups.Single(group => group.Id == "hero");
        Assert.Equal(3, hero.ActivationTokens);
        Assert.Equal(heroUsed, hero.ActivationsUsed);
        Assert.Equal(patrolUsed, room.Board.Groups.Single(group => group.Id == "patrol").ActivationsUsed);
    }

    [Fact]
    public async Task CommandPlayTracksFirstPlayBySeatAndRound()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("read-signals", "unit", Unit, RuleTiming.CommandCardPlay,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                    {"type":"compare","ref":"card.playSeat","operator":"neq","value":{"ref":"source.seat"}},
                    {"type":"compare","ref":"card.firstPlayThisRound","operator":"eq","value":true}]}
                """, Database.Json)
        };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await Place(red, "p1", 1, 1, token);
        var ownHand = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        var blueHand = await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01", count = 4 }, token);
        var ownCard = Assert.Single(ownHand.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        var cards = blueHand.Zones.Single(zone => zone.Id == "p2-hand").Cards;
        Assert.Equal(0, Score(await red.Apply(new { type = "card.move", cardId = ownCard.Id, toZoneId = "p1-play" }, token)));
        Assert.Equal(0, Score(await blue.Apply(new { type = "card.move", cardId = cards[0].Id, toZoneId = "p2-discard" }, token)));
        Assert.Equal(1, Score(await Play(1)));
        Assert.Equal(0, Score(await blue.Apply(new { type = "undo" }, token)));
        Assert.Equal(1, Score(await Play(1)));
        Assert.Equal(1, Score(await Play(2)));

        var between = await red.Apply(new { type = "round.end" }, token);
        if (between.Phase == "status")
        {
            var initiative = between.Initiative == "p1" ? red : blue;
            await initiative.Apply(new { type = "round.statusDone" }, token);
        }
        var next = await Play(3);
        Assert.Equal(blueHand.Round + 1, next.Round);
        Assert.Equal(2, Score(next));

        Task<TableView> Play(int index) => blue.Apply(new { type = "card.move", cardId = cards[index].Id, toZoneId = "p2-play" }, token);
        static int Score(TableView table) => table.Trackers.Single(tracker => tracker.Id == "vp-p1").Value;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PrivateCommandInspectionAndReorderingNeverExposeOptionsOrDiscard(int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var look = Effect("review", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"inspectCommandHand"}""",
            """{"type":"arrangeDeck","deck":"p2-deck","count":3,"orderOnly":true}""");
        var room = await Create(http, token, [look]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01" }, token);
        for (var i = 1; i <= count; i++)
            await blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = $"p2-card-0{i}" }, token);

        var seen = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var option = Assert.Single(seen.Action.Choice!.Options!);
        Assert.Equal(demo.Cards.Single(card => card.Id == "p2-card-01").Name, option.Label);
        Assert.Null((await blue.View(view => view.Seq == seen.Seq, token)).Action.Choice!.Options);
        var arrange = await red.Apply(Choose(seen, option.Id), token);
        Assert.Equal(count, arrange.Action.Choice!.Options!.Length);
        Assert.Null((await blue.View(view => view.Seq == arrange.Seq, token)).Action.Choice!.Options);
        var top = arrange.Action.Choice.Options[^1];
        var result = await red.Apply(Choose(arrange, top.Id), token);
        if (count == 3)
            result = await red.Apply(Choose(result, result.Action.Choice!.Options![0].Id), token);
        Assert.Null(result.Action.Choice);
        Assert.Empty(result.Zones.Single(zone => zone.Id == "p2-discard").Cards);
        var drawn = await blue.Apply(new { type = "card.draw", fromZoneId = "p2-deck", toZoneId = "p2-hand", count = 1 }, token);
        Assert.Equal(top.Id, drawn.Zones.Single(zone => zone.Id == "p2-hand").Cards.Last().Id);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task InspectionOnlyRevealsTheChosenDiscardAndUndoesItsCost(int count, bool discard)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("review", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"inspectCommandHand","mayDiscard":true,
             "onSuccess":[{"type":"resource","target":"owner","resourceId":"vp-p1",
             "delta":{"ref":"discardedCommand.cost"}}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        for (var i = 0; i < count; i++)
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = $"p2-card-0{2+i}" }, token);
        var seen = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var options = seen.Action.Choice!.Options!;
        Assert.Equal(count + 1, options.Length);
        Assert.Null((await blue.View(v => v.Seq == seen.Seq, token)).Action.Choice!.Options);
        var result = await red.Apply(Choose(seen, discard ? options[1].Id : options[^1].Id), token);
        Assert.Equal(discard ? 2 : 0, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        var pile = result.Zones.Single(z => z.Id == "p2-discard").Cards;
        if (discard)
            Assert.Equal("p2-card-03", Assert.Single(pile).DefId);
        else
            Assert.Empty(pile);
        Assert.All(result.Zones.Single(z => z.Id == "p2-hand").Cards, card => Assert.Null(card.DefId));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p2-discard").Cards);
        var owner = await blue.View(v => v.Seq == undo.Seq, token);
        Assert.Equal(Enumerable.Range(2, count).Select(i => $"p2-card-0{i}"),
            owner.Zones.Single(z => z.Id == "p2-hand").Cards.Select(card => card.DefId));
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, "跳过")]
    [InlineData(false, true, "对方")]
    [InlineData(true, true, "己方")]
    [InlineData(true, true, "对方")]
    [InlineData(true, true, "跳过")]
    public async Task BothCommandTopsOfferOnePrivateDiscardAndUndo(bool own, bool other, string? pick)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("survey", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"inspectBothCommandTops"}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        foreach (var (session, seat, present) in new[] { (red, "p1", own), (blue, "p2", other) })
            if (present)
                for (var i = 1; i <= 2; i++)
                    await session.Apply(new { type = "card.add", zoneId = $"{seat}-deck", defId = $"{seat}-card-0{i}" }, token);

        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (pick is not null)
        {
            var choices = view.Action.Choice!.Options!;
            Assert.Equal(own && other ? 3 : 2, choices.Length);
            Assert.Null((await blue.View(v => v.Seq == view.Seq, token)).Action.Choice!.Options);
            var selected = Assert.Single(choices, option => option.Label.StartsWith(pick, StringComparison.Ordinal));
            view = await red.Apply(Choose(view, selected.Id), token);
        }
        Assert.Null(view.Action.Choice);
        foreach (var (seat, label) in new[] { ("p1", "己方"), ("p2", "对方") })
        {
            var pile = view.Zones.Single(z => z.Id == $"{seat}-discard").Cards;
            if (pick == label)
                Assert.Equal($"{seat}-card-01", Assert.Single(pile).DefId);
            else
                Assert.Empty(pile);
        }
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.All(undo.Zones.Where(z => z.Kind == "discard"), z => Assert.Empty(z.Cards));
        foreach (var (session, seat, present) in new[] { (red, "p1", own), (blue, "p2", other) })
        {
            if (!present)
                continue;
            var drawn = await session.Apply(new { type = "card.draw", fromZoneId = $"{seat}-deck",
                toZoneId = $"{seat}-hand", count = 2 }, token);
            Assert.Equal(new[] { $"{seat}-card-01", $"{seat}-card-02" },
                drawn.Zones.Single(z => z.Id == $"{seat}-hand").Cards.Select(c => c.DefId));
        }
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, null)]
    [InlineData(3, null)]
    [InlineData(3, "弃掉哪张指令牌？按费用得分")]
    public async Task InspectCommandTopKeepsUnchosenCardsPrivateAndOrdered(int count, string? prompt)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("inspect", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"inspectCommandTop","count":2,
             "onSuccess":[{"type":"resource","target":"owner","resourceId":"vp-p1",
             "delta":{"ref":"discardedCommand.cost"}}]}
            """);
        if (prompt is not null)
            effect.Operations[0].Arguments!["prompt"] = JsonSerializer.SerializeToElement(prompt);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        for (var i = 0; i < count; i++)
            await blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = $"p2-card-0{3-i}" }, token);
        var result = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (count > 1)
        {
            var options = result.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            Assert.Equal(prompt ?? "从对方牌堆顶2张指令牌中弃掉哪张？", result.Action.Choice.Prompt);
            var hidden = (await blue.View(v => v.Seq == result.Seq, token)).Action.Choice!;
            Assert.Null(hidden.Options);
            Assert.Null(hidden.Prompt);
            result = await red.Apply(Choose(result, options[0].Id), token);
        }
        Assert.Null(result.Action.Choice);
        Assert.Equal(count == 0 ? 0 : 2, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        var pile = result.Zones.Single(z => z.Id == "p2-discard").Cards;
        if (count == 0)
            Assert.Empty(pile);
        else
            Assert.Equal("p2-card-03", Assert.Single(pile).DefId);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p2-discard").Cards);
        if (count > 0)
        {
            var drawn = await blue.Apply(new { type = "card.draw", fromZoneId = "p2-deck", toZoneId = "p2-hand", count }, token);
            Assert.Equal(Enumerable.Range(0, count).Select(i => $"p2-card-0{3-i}"),
                drawn.Zones.Single(z => z.Id == "p2-hand").Cards.Select(c => c.DefId));
        }
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    public async Task RandomDiscardOnlyContinuesAfterPayment(int own, int other)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("exchange", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"discardRandomCommands","side":"owner","count":1,
             "onSuccess":[{"type":"discardRandomCommands","side":"opponent","count":2}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        if (own > 0)
            await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01", count = own }, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01", count = other }, token);
        var result = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(Math.Min(own, 1), result.Zones.Single(z => z.Id == "p1-discard").Cards.Count());
        var discarded = result.Zones.Single(z => z.Id == "p2-discard").Cards;
        Assert.Equal(own == 0 ? 0 : Math.Min(other, 2), discarded.Select(card => card.Id).Distinct().Count());
        Assert.All(discarded, card => Assert.Equal("p2-card-01", card.DefId));
        Assert.All(result.Zones.Single(z => z.Id == "p2-hand").Cards, card => Assert.Null(card.DefId));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(own, undo.Zones.Single(z => z.Id == "p1-hand").Cards.Count());
        Assert.Equal(other, undo.Zones.Single(z => z.Id == "p2-hand").Cards.Count());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(3, false)]
    public async Task CommandDrawOnlyOffersFreshCardsAndResumesOnce(int count, bool discard)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("study", "unit", Unit, RuleTiming.ActivationStart, discard
            ? """{"type":"drawCommands","count":2,"discardOnePrompt":"选择弃牌"}"""
            : """{"type":"drawCommands","count":2}""");
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var old = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        var original = Assert.Single(old.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        for (var i = 1; i <= count; i++)
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = $"p1-card-0{i}" }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (discard && count > 1)
        {
            var other = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Null(other.Action.Choice!.Options);
            Assert.All(other.Zones.Single(z => z.Id == "p1-hand").Cards, c => Assert.Null(c.DefId));
            var options = view.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            Assert.DoesNotContain(options, option => option.Id == original);
            view = await red.Apply(Choose(view, options[0].Id), token);
            Assert.Equal(options[0].Id, Assert.Single(view.Zones.Single(z => z.Id == "p1-discard").Cards).Id);
        }
        Assert.Null(view.Action.Choice);
        var hand = view.Zones.Single(z => z.Id == "p1-hand");
        Assert.Contains(hand.Cards, c => c.Id == original);
        Assert.Equal(Math.Max(0, count - 2), view.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Equal(1 + Math.Min(2, count) - (discard && count > 0 ? 1 : 0), hand.Count);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(original, Assert.Single(undo.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
        Assert.Equal(count, undo.Zones.Single(z => z.Id == "p1-deck").Count);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p1-discard").Cards);
    }

    [Fact]
    public async Task OpponentPicksFiguresWithoutChangingTheSourceOrItsModifiedSpeed()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("relay", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"modifyStat","stat":"speed","delta":1,"duration":{"type":"round"},"target":{"kind":"self"}}""",
            """
            {"type":"chooseTargets","target":{"kind":"enemy","objectKind":"figure"},"chooseSeat":"opponent",
             "maxCount":2,"storeAs":"picked","prompt":"选择棋子"}
            """,
            """
            {"type":"forEachTarget","target":{"kind":"context","selector":"picked"},"limit":2,
             "operations":[{"type":"if","condition":{"type":"compare","ref":"iteration.target",
               "operator":"in","value":{"ref":"picked"}},"then":[{"type":"damage","amount":1}]}]}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"source.attackType","operator":"eq","value":"ranged"},
             "then":[{"type":"extraMovement","target":{"kind":"self"},"points":{"sum":[{"ref":"source.speed"},2]}}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var source = await Place(red, "p1", 1, 1, token);
        var target = await Place(blue, "p2", 2, 1, token);
        await Place(blue, "p2", 3, 1, token);
        var start = await red.Apply(new { type = "activation.start", groupId = source.Id }, token);
        Assert.Null(start.Action.Choice!.Options);
        var first = await blue.View(v => v.Seq == start.Seq, token);
        var id = target.FigureIds[0];
        var second = await blue.Apply(Choose(first, id), token);
        var options = second.Action.Choice!.Options!;
        Assert.DoesNotContain(options, option => option.Id == id);
        var result = await blue.Apply(Choose(second, options.Single(o => o.Label == "不再选目标").Id), token);
        Assert.Equal(7, result.Action.MovementPoints);
        Assert.Equal(id, Assert.Single(result.Figures, f => f.Damage == 1).Id);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.All(undo.Figures, f => Assert.Equal(0, f.Damage));
    }

    // 任务效果归触发它的一方。写明 chooseSeat 后，谁触发都由指定的一方选棋子。
    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    public async Task MissionNamesTheSeatThatPicksAFigure(string trigger)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("helper", "scenario", "supplies", RuleTiming.RoundEnd,
            """
            {"type":"choose","choiceId":"helper","chooseSeat":"p2","required":true,"prompt":"选择帮手",
             "source":{"kind":"playerChoice","objectKind":"figure","seat":"p2"}}
            """,
            """{"type":"damage","amount":1,"target":{"kind":"context","selector":"choice.helper"}}""");
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await Place(red, "p1", 1, 1, token);
        var helper = await Place(blue, "p2", 2, 1, token);
        await Place(blue, "p2", 3, 1, token);

        var ended = await (trigger == "p1" ? red : blue).Apply(new { type = "round.end" }, token);
        var onlooker = trigger == "p1" ? ended : await red.View(view => view.Seq == ended.Seq, token);
        Assert.Equal("p2", onlooker.Action.WaitingFor);
        Assert.Null(onlooker.Action.Choice!.Options);
        var waiting = trigger == "p2" ? ended : await blue.View(view => view.Seq == ended.Seq, token);
        Assert.Equal(2, waiting.Action.Choice!.Options!.Length);
        var result = await blue.Apply(Choose(waiting, helper.FigureIds[0]), token);
        Assert.Equal(helper.FigureIds[0], Assert.Single(result.Figures, figure => figure.Damage == 1).Id);
    }

    [Theory]
    [InlineData("p1", 0, 1)]
    [InlineData("p2", 3, 1)]
    public async Task RedrawnCommandsStayPrivateUntilPlayed(string seat, int inHand, int inDeck)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("redraw", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"redrawCommandHand","count":2,"prompt":"选择阵营"}""");
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var owner = seat == "p1" ? red : blue;
        var other = seat == "p1" ? blue : red;
        for (var i = 1; i <= inHand + inDeck; i++)
            await owner.Apply(new { type = "card.add", zoneId = seat + (i <= inHand ? "-hand" : "-deck"),
                defId = $"{seat}-card-0{i}" }, token);
        var prompt = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var result = await red.Apply(Choose(prompt, seat), token);
        Assert.Null(result.Action.Choice);
        var blueView = await blue.View(v => v.Seq == result.Seq && v.Action.Choice is null, token);
        var (view, hidden) = seat == "p1" ? (result, blueView) : (blueView, result);
        var cards = view.Zones.Single(z => z.Id == seat + "-hand").Cards;
        Assert.Equal(Math.Min(2, inHand + inDeck), cards.Length);
        Assert.Equal(inHand + inDeck - cards.Length, view.Zones.Single(z => z.Id == seat + "-deck").Count);
        Assert.All(hidden.Zones.Single(z => z.Id == seat + "-hand").Cards, c => Assert.Null(c.DefId));
        var played = await owner.Apply(new { type = "card.playCommands", plays = new[] { new { cardId = cards[0].Id } } }, token);
        var seen = await other.View(v => v.Seq == played.Seq, token);
        Assert.Equal(cards[0].DefId, Assert.Single(seen.Zones.Single(z => z.Id == seat + "-discard").Cards).DefId);
        await owner.Apply(new { type = "undo" }, token);
        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(inHand, restored.Zones.Single(z => z.Id == seat + "-hand").Count);
        Assert.Equal(inDeck, restored.Zones.Single(z => z.Id == seat + "-deck").Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task RandomReturnPrecedesDeckDiscardAndRestoresHandOnUndo(int inHand)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("return", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"returnRandomCommand"}""", """{"type":"discardCommandTop","count":2}""");
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = "p2-card-03" }, token);
        for (var i = 1; i <= inHand; i++)
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = $"p2-card-0{i}" }, token);
        var result = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var pile = result.Zones.Single(z => z.Id == "p2-discard").Cards;
        Assert.Equal(inHand == 0 ? 1 : 2, pile.Length);
        Assert.Equal("p2-card-03", pile[^1].DefId);
        if (inHand > 0)
            Assert.True(pile[0].DefId is "p2-card-01" or "p2-card-02");
        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(inHand, restored.Zones.Single(z => z.Id == "p2-hand").Count);
        Assert.Equal(1, restored.Zones.Single(z => z.Id == "p2-deck").Count);
        Assert.Empty(restored.Zones.Single(z => z.Id == "p2-discard").Cards);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task CommandDeckPaymentIsPrivateAllOrNothingAndUndoable(int count, bool pay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("offer", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"offerCommandDiscard","count":2,"prompt":"是否支付？",
             "onSuccess":[{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}],
             "onFailure":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        for (var i = 1; i <= count; i++)
            await blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = $"p2-card-0{i}" }, token);
        var seen = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var result = seen;
        if (count >= 2)
        {
            Assert.Null(seen.Action.Choice!.Options);
            var request = await blue.View(v => v.Seq == seen.Seq, token);
            var options = request.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            Assert.Equal("从牌堆顶弃置 2 张指令牌", options[0].Label);
            result = await blue.Apply(Choose(request, pay ? "pay" : options[1].Id), token);
        }
        Assert.Null(result.Action.Choice);
        Assert.Equal(pay ? 0 : 1, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(pay ? 1 : 0, result.Trackers.Single(t => t.Id == "vp-p2").Value);
        var pile = result.Zones.Single(z => z.Id == "p2-discard").Cards;
        Assert.Equal(pay ? 2 : 0, pile.Length);
        Assert.All(pile, card => Assert.True(card.FaceUp));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p2-discard").Cards);
        Assert.Equal(count, undo.Zones.Single(z => z.Id == "p2-deck").Count);
        Assert.All(undo.Trackers.Where(t => t.Id is "vp-p1" or "vp-p2"), t => Assert.Equal(0, t.Value));
        if (pay)
        {
            var drawn = await blue.Apply(new { type = "card.draw", fromZoneId = "p2-deck", toZoneId = "p2-hand", count = 2 }, token);
            Assert.Equal(pile.Select(card => card.Id), drawn.Zones.Single(z => z.Id == "p2-hand").Cards.Select(card => card.Id));
        }
    }

    [Fact]
    public async Task PublicCommandDiscardCreditsItsActualCostAndUndoesWithIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("trade", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"chooseMoveCard","zone":"owner.hand","destination":"owner.discard","deck":"command",
             "prompt":"选择指令牌","onSuccess":[{"type":"resource","target":"owner","resourceId":"vp-p1",
             "delta":{"ref":"discardedCommand.cost"}}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-03" }, token);
        var offer = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var result = await red.Apply(Choose(offer, Assert.Single(offer.Action.Choice!.Options!).Id), token);
        Assert.Equal(2, result.Trackers.Single(item => item.Id == "vp-p1").Value);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undo.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Single(undo.Zones.Single(zone => zone.Id == "p1-hand").Cards);
    }

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("cancel")]
    [InlineData("spent")]
    [InlineData("far")]
    [InlineData("own")]
    [InlineData("wrongTag")]
    public async Task ReadySupportAttacksOnlyTheActivatingEnemy(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var counter = Effect("counter", "card", card, RuleTiming.ActivationStart,
            """
            {"type":"extraAttack","attacker":{"kind":"self","objectKind":"figure"},"requireCandidate":true,
             "target":{"kind":"context","selector":"activation.figure","objectKind":"figure"},
             "attackModifiers":{"pierce":2}}
            """,
            """{"type":"exhaustGroup","groupRef":"source.groupId"}""",
            """{"type":"applyCondition","conditionId":"tired","target":{"kind":"self"}}""") with
        {
            Source = new("card", card) { CommandResponse = "support" },
            Conditions = new("compare") { Ref = "source.groupReady", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(true) }
        };
        var room = await Create(http, token, [counter], demo =>
        {
            var configured = NestedAttackPackage(demo);
            return configured with
            {
                Conditions = [.. demo.Conditions, new("tired", "迟缓", "#8866aa")],
                Cards = demo.Cards.Select(c => c.Id == card ? c with
                    { Cost = 0, CommandUser = new(null, null, ["guard"]) }
                    : c.Id == "p1-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray(),
                Units = configured.Units.Select(u => u with { Figures = 1, Size = new(1, 1),
                    Tags = mode == "wrongTag" ? ["scout"] : ["guard"], Attack = new("melee", ["strike"]), Surges = [] }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 2, 2, token);
        await Place(blue, "p2", 5, 1, token);
        var ready = await Place(blue, "p2", mode == "far" ? 4 : 2, 1, token);
        var user = ready.FigureIds[0];
        if (mode == "spent")
            await blue.Apply(new { type = "group.setActivated", groupId = ready.Id, activated = true }, token);
        if (mode == "cancel")
            await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-02" }, token);
        var owner = mode == "own" ? red : blue;
        var zoneId = mode == "own" ? "p1-hand" : "p2-hand";
        await owner.Apply(new { type = "card.add", zoneId, defId = card, count = 2 }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode is "play" or "skip" or "cancel")
        {
            Assert.Null(view.Action.Choice!.Options);
            Assert.Null(view.Action.Choice.Prompt);
            var ask = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Equal(new[] { user, "@skip" }, ask.Action.Choice!.Options!.Select(o => o.Id));
            var chosen = await blue.Apply(Choose(ask, mode == "skip" ? "@skip" : user), token);
            view = await red.View(v => v.Seq == chosen.Seq && (mode != "play" || v.Action.Choice is null), token);
            if (mode == "cancel")
                view = await red.Apply(Choose(view, view.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, view.Action.ActionsLeft);
        Assert.Equal(mode is "spent" or "play", view.Groups.Single(g => g.Id == ready.Id).Activated);
        Assert.Equal(mode == "play", view.Figures.Single(f => f.Id == user).Conditions.Contains("tired"));
        Assert.Equal(mode is "play" or "cancel" ? 1 : 0, view.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        if (mode != "play")
        {
            Assert.Empty(view.Rolls);
            return;
        }
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(user, roll.AttackerFigureId);
        Assert.Equal(actor.FigureIds[0], roll.Target?.Id);
        Assert.Equal(2, roll.Modifiers.Pierce);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.False(undo.Groups.Single(g => g.Id == ready.Id).Activated);
        Assert.DoesNotContain("tired", undo.Figures.Single(f => f.Id == user).Conditions);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == "p2-hand").Cards.Length);
    }

    [Theory]
    [InlineData("pay")]
    [InlineData("discard")]
    [InlineData("cancel")]
    [InlineData("wrongTag")]
    [InlineData("ordinary")]
    public async Task CommandPlayAreaGrantsAnExhaustibleAbilityOnlyAfterResolution(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, [
            Effect("deploy", "card", card, RuleTiming.CommandCardPlay,
                """{"type":"strain","target":{"kind":"self"},"amount":1}""") with { Cost = new("action", 1) },
            Effect("support", "card", card, RuleTiming.EffectActivate,
                """{"type":"extraMovement","target":{"kind":"self"},"points":1}""") with
            {
                Mode = "activated", Cost = new() { Exhaust = true },
                Source = new("card", card) { GrantTo = new("playerChoice") { ObjectKind = "figure", Tags = ["guard"] } }
            }
        ], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id == Unit ? u with
                { Tags = mode == "wrongTag" ? ["scout"] : ["guard"], Health = 10 } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id switch
            {
                card => c with { CommandStayInPlay = mode != "ordinary", Cost = 1,
                    CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } },
                "p2-card-03" => c with { CommandCancel = new(true, 3, null) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        static CardView[] Cards(TableView v, string zone) => v.Zones.Single(z => z.Id == zone).Cards;
        async Task<string> Add(TableSession player, string zoneId, string defId) =>
            Cards(await player.Apply(new { type = "card.add", zoneId, defId }, token), zoneId).Last().Id;
        var id = await Add(red, "p1-hand", card);
        var other = await Add(red, "p1-hand", "p1-card-02");
        var counter = mode == "cancel" ? await Add(blue, "p2-hand", "p2-card-03") : null;
        if (mode == "discard")
            await Add(red, "p1-deck", "p1-card-03");
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId = id, figureId } } }, token);
        if (counter is not null)
        {
            var offered = await blue.View(v => v.Seq == view.Seq, token);
            var canceled = await blue.Apply(Choose(offered, counter), token);
            view = await red.View(v => v.Seq == canceled.Seq, token);
        }
        if (mode == "discard")
            view = await red.Apply(Choose(view, "1"), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(start.Action.ActionsLeft - (counter is null ? 1 : 0), view.Action.ActionsLeft);
        Assert.Equal(mode is "cancel" or "discard" ? 0 : 1, view.Figures.Single(f => f.Id == figureId).Damage);
        if (mode is "cancel" or "ordinary")
        {
            Assert.Contains(Cards(view, "p1-discard"), c => c.Id == id);
            Assert.DoesNotContain(Cards(view, "p1-play"), c => c.Id == id);
            return;
        }
        CardView Held(TableView v) => Cards(v, "p1-play").Single(c => c.Id == id);
        Assert.True(Held(view).FaceUp);
        Assert.Null(Held(view).AttachedToGroupId);
        var next = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId = other } } }, token);
        Assert.Equal(view.Action.ActionsLeft, next.Action.ActionsLeft);
        if (mode == "wrongTag")
        {
            Assert.DoesNotContain(next.Action.Available, a => a.Type == "effect.activate" && a.Enabled);
            return;
        }
        var option = Assert.Single(next.Action.Available, a => a.Type == "effect.activate" && a.Enabled);
        var used = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.True(Held(used).Exhausted);
        Assert.Equal(next.Action.MovementPoints + 1, used.Action.MovementPoints);
        Assert.Equal(next.Action.ActionsLeft, used.Action.ActionsLeft);
        Assert.DoesNotContain(used.Action.Available, a => a.Type == "effect.activate" && a.Enabled);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.False(Held(undo).Exhausted);
        Assert.Equal(next.Action.MovementPoints, undo.Action.MovementPoints);
    }

    [Theory]
    [InlineData("play")]
    [InlineData("empty")]
    [InlineData("blocked")]
    [InlineData("skip")]
    [InlineData("unpaid")]
    [InlineData("cancel")]
    [InlineData("wrongUser")]
    [InlineData("noExport")]
    [InlineData("surge")]
    public async Task CommandExchangeReturnsOnlyPaymentBeforeDrawing(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string response = "p1-card-01", payment = "p1-card-02";
        var surge = mode == "surge";
        var exchange = Effect("exchange", "unit", Unit, surge ? RuleTiming.AttackSurgeResolve : RuleTiming.ActivationStart, """
            {"type":"exchangeCommandDiscards","prompt":"选择对方手牌","paymentPrompt":"选择支付"}
            """) with
        {
            Completion = mode == "noExport" ? null : new("exchange.payment"),
            NameZh = "演习弃牌", Cost = surge ? new("surge", 1) : null
        };
        var follow = Effect("recover", "card", response, RuleTiming.EffectAfter,
            """{"type":"returnExchangePayment"}""", """{"type":"drawCommands","count":1}""") with
        {
            Source = new("card", response) { CommandResponse = "exchange" },
            Conditions = new("compare") { Ref = "effect.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(exchange.Id) }
        };
        var effects = new List<EffectDef> { exchange, follow };
        foreach (var card in new[] { payment, "p1-card-03" })
            effects.Add(Effect($"count-{card}", "card", card, RuleTiming.CardDraw,
                """{"type":"resource","target":"owner","resourceId":"vp-p1","delta":1}"""));
        if (surge)
            effects.Add(Effect("bonus", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"surge","delta":4}"""));
        if (mode == "blocked")
            effects.Insert(0, Effect("block", "unit", Unit, RuleTiming.ActivationStart, """{"type":"preventCommandDraw"}"""));
        var room = await Create(http, token, effects.ToArray(), demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id switch
            {
                response => c with { CommandUser = mode == "wrongUser" ? new("重装兵甲", null, null)
                    : new(null, null, null) { AnyFigure = true } },
                "p2-card-03" => c with { CommandCancel = new(true, 3, null) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var defender = surge ? await Place(blue, "p2", 2, 1, token) : null;
        static CardView[] Cards(TableView v, string id) => v.Zones.Single(z => z.Id == id).Cards;
        async Task<string> Add(TableSession seat, string zoneId, string defId) =>
            Cards(await seat.Apply(new { type = "card.add", zoneId, defId }, token), zoneId).Last().Id;
        var old = await Add(red, "p1-discard", payment);
        var pay = await Add(red, "p1-hand", payment);
        var command = await Add(red, "p1-hand", response);
        var target = await Add(blue, "p2-hand", "p2-card-02");
        var counter = mode == "cancel" ? await Add(blue, "p2-hand", "p2-card-03") : null;
        if (mode != "empty")
            await Add(red, "p1-deck", "p1-card-03");
        var look = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (defender is not null)
        {
            var attack = await red.Apply(new { type = "attack.declare", attackerFigureId = group.FigureIds[0],
                target = new { kind = "figure", id = defender.FigureIds[0] } }, token);
            var option = attack.Action.Choice!.Options!.Single(o => o.Label.Contains("演习弃牌"));
            look = await red.Apply(Choose(attack, option.Id), token);
        }
        var cost = await red.Apply(Choose(look, target), token);
        var result = await red.Apply(Choose(cost, mode == "unpaid" ? "@skip" : pay), token);
        var offered = mode is not ("unpaid" or "wrongUser" or "noExport");
        if (offered)
        {
            Assert.Equal(new[] { "play", "@skip" }, result.Action.Choice!.Options!.Select(o => o.Id));
            Assert.Equal(new[] { old, pay }, Cards(result, "p1-discard").Select(c => c.Id));
            var waiting = await blue.View(v => v.Seq == result.Seq && Cards(v, "p1-discard").Length == 2, token);
            Assert.Null(waiting.Action.Choice!.Options);
            Assert.Null(waiting.Action.Choice.Prompt);
            result = await red.Apply(Choose(result, mode == "skip" ? "@skip" : "play"), token);
            if (counter is not null)
            {
                var cancel = await blue.View(v => v.Seq == result.Seq && v.Action.Choice?.Options is not null, token);
                await blue.Apply(Choose(cancel, counter), token);
                result = await red.View(v => v.Seq == cancel.Seq && v.Action.Choice is null, token);
            }
        }
        if (surge)
        {
            Assert.Equal("surge", result.Action.Choice?.Kind);
            Assert.Contains(Cards(result, "p1-hand"), c => c.Id == pay);
            result = await red.Apply(Choose(result, "finish"), token);
        }
        Assert.Null(result.Action.Choice);
        var success = mode is "play" or "empty" or "blocked" or "surge";
        Assert.Equal(success || mode == "unpaid", Cards(result, "p1-hand").Any(c => c.Id == pay));
        Assert.Contains(Cards(result, "p1-discard"), c => c.Id == old);
        Assert.Equal(offered && mode != "skip", Cards(result, "p1-discard").Any(c => c.Id == command));
        Assert.Equal(mode != "unpaid", Cards(result, "p2-discard").Any(c => c.Id == target));
        Assert.Equal(mode is "play" or "surge", Cards(result, "p1-hand").Any(c => c.DefId == "p1-card-03"));
        Assert.Equal(mode is "play" or "surge" ? 1 : 0, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(new[] { pay, command }, Cards(undo, "p1-hand").Select(c => c.Id));
        Assert.Equal(old, Assert.Single(Cards(undo, "p1-discard")).Id);
        Assert.Empty(Cards(undo, "p2-discard"));
        Assert.Equal(mode == "empty" ? 0 : 1, Cards(undo, "p1-deck").Length);
    }

    [Fact]
    public async Task ExchangeCommandDiscardsKeepsOpponentHandPrivateAndUsesMinimumCost()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("compare-orders", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"exchangeCommandDiscards","prompt":"查看对方手牌","paymentPrompt":"选择支付"}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        var redReady = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-02" }, token);
        var pay = Card(redReady, "p1-hand", "p1-card-02");
        await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01" }, token);
        var blueReady = await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var target = Card(blueReady, "p2-hand", "p2-card-02");
        var start = new { type = "activation.start", groupId = group.Id };
        var look = await red.Apply(start, token);
        Assert.Equal(2, look.Action.Choice!.Options!.Length);
        var waiting = await blue.View(view => view.Seq == look.Seq && view.Action.Choice is not null, token);
        Assert.Null(waiting.Action.Choice!.Options);
        Assert.DoesNotContain(look.Zones.Single(zone => zone.Id == "p2-hand").Cards, card => card.DefId is not null);

        var payment = await red.Apply(Choose(look, target.Id), token);
        Assert.Equal(new[] { pay.Id, "@skip" }, payment.Action.Choice!.Options!.Select(option => option.Id));
        var skipped = await red.Apply(Choose(payment, "@skip"), token);
        Assert.Empty(skipped.Zones.Single(zone => zone.Id == "p2-discard").Cards);
        await red.Apply(new { type = "undo" }, token);

        look = await red.Apply(start, token);
        payment = await red.Apply(Choose(look, target.Id), token);
        var discarded = await red.Apply(Choose(payment, pay.Id), token);
        Assert.Equal(pay.Id, Card(discarded, "p1-discard", "p1-card-02").Id);
        Assert.Equal(target.Id, Card(discarded, "p2-discard", "p2-card-02").Id);
        Assert.Single(discarded.Zones.Single(zone => zone.Id == "p1-hand").Cards);

        static CardView Card(TableView table, string zone, string definition) =>
            Assert.Single(table.Zones.Single(item => item.Id == zone).Cards, card => card.DefId == definition);
    }

    [Theory]
    [InlineData("hand", "discard", "p1-card-01")]
    [InlineData("discard", "deck", "p1-card-02")]
    public async Task ChooseMoveCardMovesOnlyTheSelectedInstanceAndRunsSuccessOperations(
        string source, string destination, string defId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("move-practice-card", "unit", Unit, RuleTiming.ActivationStart, $$"""
            {"type":"chooseMoveCard","zone":"owner.{{source}}","destination":"owner.{{destination}}",
              "prompt":"选择一张演习牌","deck":"command","optional":true,"shuffle":{{(destination == "deck" ? "true" : "false")}},
              "onSuccess":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var zoneId = $"p1-{source}";
        var destinationId = $"p1-{destination}";
        var initial = await red.Apply(new { type = "card.add", zoneId, defId, count = 2 }, token);
        var cards = Zone(initial, zoneId).Cards.Select(card => card.Id).ToArray();
        var start = new { type = "activation.start", groupId = group.Id };
        var offer = await red.Apply(start, token);
        Assert.Equal(cards.Append("@skip"), offer.Action.Choice!.Options!.Select(option => option.Id));
        var other = await blue.View(view => view.Seq == offer.Seq && view.Action.Choice is not null, token);
        Assert.Null(other.Action.Choice!.Options);

        var skipped = await red.Apply(Choose(offer, "@skip"), token);
        Assert.Empty(Zone(skipped, destinationId).Cards);
        Assert.Equal(0, Score(skipped));
        await red.Apply(new { type = "undo" }, token);

        offer = await red.Apply(start, token);
        var moved = await red.Apply(Choose(offer, cards[1]), token);
        Assert.Equal(cards[0], Assert.Single(Zone(moved, zoneId).Cards).Id);
        var card = Assert.Single(Zone(moved, destinationId).Cards);
        Assert.Equal(destination == "discard" ? cards[1] : "0", card.Id);
        Assert.Equal(destination == "discard" ? defId : null, card.DefId);
        Assert.Equal(1, Score(moved));

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cards, Zone(undone, zoneId).Cards.Select(item => item.Id));
        Assert.Empty(Zone(undone, destinationId).Cards);
        Assert.Equal(0, Score(undone));

        static ZoneView Zone(TableView table, string id) => table.Zones.Single(zone => zone.Id == id);
        static int Score(TableView table) => table.Trackers.Single(tracker => tracker.Id == "vp-p1").Value;
    }

    [Fact]
    public async Task UnchangedAutomaticTargetIsReportedWithoutUsingLimit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("clear-guard", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"setDamageImmunity","enabled":false,
             "target":{"kind":"playerChoice","objectKind":"figure","relation":"ally","includeSelf":true}}
            """) with
        {
            Timing = [RuleTiming.ActivationStart, RuleTiming.ActivationEnd],
            Limits = new(PerTask: 1)
        };
        var room = await Create(http, token, [effect], package => package with
        {
            Units = package.Units.Select(u => u.Id == Unit ? u with { Figures = 1 } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        Check(await red.Apply(new { type = "activation.start", groupId = group.Id }, token));
        Check(await red.Apply(new { type = "activation.end" }, token));

        void Check(TableView view)
        {
            Assert.Null(view.Action.Choice);
            Assert.Equal(group.FigureIds[0], Assert.Single(view.Figures).Id);
            var report = Assert.Single(view.Log, entry => entry.Seq == view.Seq && entry.Text.Contains($"选择了「{group.Label}」"));
            Assert.Contains("没有变化", report.Text);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardReadinessOrderCannotSkipOrPreviewAnotherSeatsHand(bool matches)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var other = Effect("adjust", "card", "p2-card-03", RuleTiming.ActivationStart,
            """{"type":"exhaust","zone":"p1-hand","chooser":"p1","cost":0,"optional":true}""")
            with { OrderBy = "controller", NameZh = "调整装置" };
        var own = Effect("signal", "card", "p2-card-03", RuleTiming.ActivationStart,
            """{"type":"exhaust","zone":"source.cardZone","optional":true,"prompt":"选择信号"}""")
            with { OrderBy = "controller", NameZh = "紧急信号" };
        var room = await Create(http, token, [other, own], package => package with
        {
            Units = package.Units.Select(u => u.Id == Enemy ? u with { Figures = 1 } : u).ToArray(),
            Cards = package.Cards.Select(c => c.Id == "p1-card-02" ? c with { Cost = 1 } : c).ToArray()
        }, "campaign");
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(blue, "p2", 1, 1, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-03" }, token);
        var added = await red.Apply(new { type = "card.add", zoneId = "p1-hand",
            defId = matches ? "p1-card-01" : "p1-card-02" }, token);
        var card = Assert.Single(added.Zones.Single(z => z.Id == "p1-hand").Cards);
        var view = await blue.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var order = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal("先结算哪项效果？", order.Prompt);
        Assert.Equal(2, order.Options!.Length);
        Assert.Contains(order.Options, o => o.Label.Contains("紧急信号"));
        var first = Assert.Single(order.Options, o => o.Label.Contains("调整装置"));
        view = await blue.Apply(Choose(view, first.Id), token);
        if (matches)
        {
            Assert.Equal("p1", view.Action.WaitingFor);
            var hand = await red.View(v => v.Seq == view.Seq && v.Action.Choice?.Options != null, token);
            Assert.Contains(hand.Action.Choice!.Options!, o => o.Id == card.Id);
            view = await red.Apply(Choose(hand, card.Id), token);
            Assert.True(Assert.Single(view.Zones.Single(z => z.Id == "p1-hand").Cards).Exhausted);
            Assert.Equal("p2", view.Action.WaitingFor);
            view = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options != null, token);
        }
        Assert.Equal("选择信号", view.Action.Choice!.Prompt);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public async Task ReadyCardOpeningChecksCandidatesBeforeActivationOrPayment(bool active, bool require, bool hasCard)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var flag = require ? ""","requireCandidate":true""" : "";
        var operation = $$"""
            {"type":"readyCard","zone":"source.cardZone","deck":"command","cost":0,"optional":true{{flag}}}
            """;
        var effect = Effect("reset", "card", "p2-card-03",
            active ? RuleTiming.EffectActivate : RuleTiming.ActivationStart, operation) with
        {
            Mode = active ? "activated" : "triggered",
            Cost = active ? null : new() { Exhaust = true, Optional = true }
        };
        var room = await Create(http, token, [effect], mode: "campaign");
        await using var blue = new TableSession(app);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(blue, "p2", 1, 1, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-03" }, token);
        var added = await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-01" }, token);
        if (hasCard)
            await blue.Apply(new { type = "card.exhaust", cardId = Card(added, "p2-card-01").Id }, token);

        var view = await blue.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(hasCard || !require, active
            ? view.Action.Available.Any(option => option.Type == "effect.activate")
            : view.Action.Choice?.Options?.Any(option => option.Id == "pay") == true);
        Assert.False(Card(view, "p2-card-03").Exhausted);

        static CardView Card(TableView table, string id) =>
            table.Zones.SelectMany(z => z.Cards).Single(c => c.DefId == id);
    }

    [Theory]
    [InlineData("""{"type":"readyCard","zone":"source.cardZone","requireCandidate":1}""")]
    [InlineData("""{"type":"readyCard","card":"source.card","requireCandidate":true}""")]
    public async Task ReadyCardOpeningRejectsInvalidCandidateFlag(string operation)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("reset", "card", "p2-card-03", RuleTiming.ActivationStart, operation);
        Assert.Contains("requireCandidate", Assert.Throws<InvalidDataException>(() =>
            PackageValidation.Validate(package with { Effects = [effect] })).Message);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("requiredEmpty")]
    [InlineData("exhaustEmpty")]
    [InlineData("both")]
    [InlineData("skip")]
    [InlineData("readyFirst")]
    [InlineData("exhaustFirst")]
    [InlineData("mandatoryTail")]
    [InlineData("requiredEmptyTail")]
    [InlineData("optionalEmptyTail")]
    public async Task CardReadinessOrderOffersOnlyUsableChoices(string scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var exhaust = scenario is "exhaustEmpty" or "exhaustFirst";
        var emptyTail = scenario is "requiredEmptyTail" or "optionalEmptyTail";
        var empty = emptyTail || scenario is "empty" or "requiredEmpty" or "exhaustEmpty";
        var zone = exhaust ? "p1-play" : "source.cardZone";
        var targetDef = exhaust ? "p1-card-01" : "p2-card-01";
        var operation = exhaust ? "exhaust" : "readyCard";
        var optional = scenario is "requiredEmpty" or "requiredEmptyTail" ? "false" : "true";
        var select = $$"""
            {"type":"{{operation}}","zone":"{{zone}}","chooser":"p2","deck":"command","cost":0,"optional":{{optional}},
             "onSuccess":[{"type":"exhaust","card":"source.card"}]}
            """;
        var equipment = Effect("adjust", "card", "p2-card-03", RuleTiming.ActivationStart,
            emptyTail || scenario == "mandatoryTail" ? [select, """{"type":"exhaust","card":"source.card"}"""] : [select])
            with { OrderBy = "controller", NameZh = "调整装置" };
        var response = Effect("signal", "unit", Enemy, RuleTiming.ActivationStart,
            """{"type":"changeMarker","markerId":"patrol","delta":1,"target":{"kind":"self"}}""") with
        {
            Mode = "activated", OrderBy = "controller", NameZh = "紧急信号", Cost = new() { Strain = 2 }
        };
        var room = await Create(http, token, [equipment, response], package => package with
        {
            Units = package.Units.Select(u => u.Id == Enemy ? u with { Figures = 1, Strain = 4 } : u).ToArray()
        }, "campaign");
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(blue, "p2", 1, 1, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "p2-card-03" }, token);
        var owner = exhaust ? red : blue;
        var added = await owner.Apply(new { type = "card.add", zoneId = exhaust ? "p1-play" : "p2-play", defId = targetDef }, token);
        var target = Card(added, targetDef).Id;
        // 重置只选横置牌，横置只选就绪牌。
        if (exhaust ? empty : !empty)
            await owner.Apply(new { type = "card.exhaust", cardId = target }, token);

        var view = await blue.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (!empty || emptyTail)
        {
            var order = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("先结算哪项效果？", order.Prompt);
            var options = order.Options!;
            var first = Assert.Single(options, o => o.Label.Contains("调整装置"));
            Assert.Contains(options, o => o.Label.Contains("紧急信号"));
            if (emptyTail || scenario == "mandatoryTail")
            {
                Assert.Equal(2, options.Length);
                if (emptyTail)
                {
                    view = await blue.Apply(Choose(view, first.Id), token);
                    Assert.True(Card(view, "p2-card-03").Exhausted);
                    Assert.Contains("紧急信号", view.Action.Choice!.Prompt);
                }
                return;
            }
            Assert.Equal(3, options.Length);
            Assert.Contains(options, o => o.Id == "@skip" && o.Label == "都不用");
            if (scenario == "both")
                return;
            if (scenario == "skip")
            {
                view = await blue.Apply(Choose(view, "@skip"), token);
                Assert.Null(view.Action.Choice);
                Assert.False(Card(view, "p2-card-03").Exhausted);
                Assert.True(Card(view, targetDef).Exhausted);
                Assert.Equal(0, Assert.Single(view.Figures).Strain);
                return;
            }
            view = await blue.Apply(Choose(view, first.Id), token);
            Assert.Contains(view.Action.Choice!.Options!, o => o.Id == target);
            view = await blue.Apply(Choose(view, target), token);
            Assert.True(Card(view, "p2-card-03").Exhausted);
            Assert.Equal(exhaust, Card(view, targetDef).Exhausted);
        }
        var prompt = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Contains("紧急信号", prompt.Prompt);
        Assert.Equal(["发动", "跳过"], prompt.Options!.Select(o => o.Label));
        view = await blue.Apply(Choose(view, "@skip"), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(0, Assert.Single(view.Figures).Strain);
        Assert.Equal(!empty, Card(view, "p2-card-03").Exhausted);

        static CardView Card(TableView table, string id) =>
            table.Zones.SelectMany(z => z.Cards).Single(c => c.DefId == id);
    }

    [Fact]
    public async Task ReadyCardFromSourceZoneKeepsChoicePrivateAndCanBeUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ready = Effect("ready-practice-card", "card", "p1-card-03", RuleTiming.CardDraw,
            """{"type":"readyCard","zone":"source.cardZone","deck":"command","cost":0}""");
        var room = await Create(http, token, [ready]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);

        var added = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        var cardId = Assert.Single(Hand(added)).Id;
        await red.Apply(new { type = "card.exhaust", cardId }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-03" }, token);
        var view = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal(cardId, Assert.Single(choice.Options!).Id);
        var opponent = await blue.View(table => table.Seq == view.Seq, token);
        Assert.Null(opponent.Action.Choice!.Options);

        var resolved = await red.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = cardId,
            seq = view.Seq, requestId = Guid.NewGuid()
        }, token);
        Assert.Null(resolved.Action.Choice);
        Assert.False(Hand(resolved).Single(card => card.Id == cardId).Exhausted);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.True(Assert.Single(Hand(undone)).Exhausted);
        Assert.Equal(1, undone.Zones.Single(zone => zone.Id == "p1-deck").Count);

        static CardView[] Hand(TableView table) => table.Zones.Single(zone => zone.Id == "p1-hand").Cards;
    }

    [Fact]
    public async Task WindowRunsMissionThenSeatsAndSkipsFalseConditionsAndRemovedCards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var card = package.Cards[0].Id;
        var room = await Create(http, token, [
            Reward("p2", "unit", Enemy, "p2", "蓝方效果"),
            Reward("p1-first", "unit", Unit, "p1", "红方第一项") with
            { Name = "Practice Advance", NameZh = "演习推进", TextZh = "牌文旧名：推进。" },
            Reward("skip", "unit", Unit, "p1", "条件不满足") with { Conditions = new("round") { Round = 9 } },
            Reward("p1-second", "unit", Unit, "p1", "红方第二项"),
            Reward("mission", "scenario", "supplies", "p1", "任务效果"),
            Effect("discard", "card", card, RuleTiming.ActivationStart,
                """{"type":"discard","card":"source.card"}""") with { LogZh = "补给箱已弃置" },
            Reward("disabled", "card", card, "p1", "弃置后不可触发")
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        await Place(blue, "p2", 3, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = card }, token);

        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(["任务效果", "红方第一项", "红方第二项", "补给箱已弃置", "蓝方效果"],
            view.Log.Where(entry => entry.Seq == view.Seq && entry.Text.Contains("生效，")).Select(entry => EffectLogText(entry.Text)));
        Assert.Contains(view.Log, entry => entry.Text.Contains($"「{ContentName.Display(package.Cards[0].Name, package.Cards[0].NameZh)}」") && entry.Text.Contains("补给箱已弃置"));
        Assert.Contains(view.Log, entry => entry.Text.Contains("「任务」") && entry.Text.Contains("0 + 1，结算后 1"));
        Assert.Contains(view.Log, entry => entry.Seq == view.Seq && entry.BatchId is not null &&
            entry.Text.StartsWith($"「{view.Figures.Single(figure => figure.Id == group.FigureIds[0]).Label}」的「演习推进」生效，红方第一项。"));
        Assert.Equal(3, view.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(1, view.Trackers.Single(item => item.Id == "vp-p2").Value);
        Assert.Empty(view.Zones.Single(zone => zone.Id == "p1-play").Cards);
        Assert.Single(view.Zones.Single(zone => zone.Id == "p1-discard").Cards);
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(4, 1, 1)]
    public async Task TargetPresenceConditionsDistinguishAdjacentAlliesFromOtherFigures(
        int allyX, int allyY, int reward)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var nearbyAlly = new ConditionExpr("hasTargets")
        {
            Target = new("adjacent") { Relation = "ally", ObjectKind = "figure" }
        };
        var ownActivation = new ConditionExpr("compare")
        {
            Ref = "source.figure", Operator = "eq", Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
        };
        var room = await Create(http, token, [
            Effect("solo", "unit", Unit, RuleTiming.ActivationEnd,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
            {
                Conditions = new("all") { All = [ownActivation, new("not") { Not = nearbyAlly }] }
            },
            Effect("partner", "unit", Unit, RuleTiming.ActivationEnd,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""") with
            {
                Conditions = new("all") { All = [ownActivation, nearbyAlly] }
            }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", allyX, allyY, token);
        await Place(blue, "p2", 2, 1, token);

        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var ended = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal(reward, ended.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task TargetPresenceConditionCanRequireMultipleCandidates()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        var ally = NoticeFigure("ally", "ally-group", "p1", Unit, 2, 1);
        var secondAlly = NoticeFigure("ally-2", "ally-2-group", "p1", Unit, 1, 2);
        room.Board.Figures.AddRange([actor, ally, secondAlly]);
        room.Board.Groups.AddRange([
            new("actor-group", "p1", Unit, "演习组", false, [actor.Id]),
            new("ally-group", "p1", Unit, "演习组", false, [ally.Id]),
            new("ally-2-group", "p1", Unit, "演习组", false, [secondAlly.Id])
        ]);
        room.Board.Activation = new("actor-group", "p1", actor.Id, 1, []);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("min-count"));
        var source = new ActiveEffect("min-count", RuleHookScope.P1, 0,
            Effect("min-count", "unit", Unit, RuleTiming.ActivationEnd,
                "{\"type\":\"resource\",\"target\":\"p1\",\"resourceId\":\"vp-p1\",\"delta\":1}"),
            "演习效果", "p1", actor.Id);
        var trigger = new RuleTrigger(RuleTiming.ActivationEnd, "activation", null);
        var state = new EffectContinuation(source, trigger,
            new(FigureId: actor.Id, Values: []));
        var target = new TargetSpec("adjacent") { Relation = "ally", ObjectKind = "figure", MinCount = 2 };
        var condition = new ConditionExpr("hasTargets") { Target = target };

        Assert.True(new EffectExecution(rules, state).Matches(condition));
        room.Board.Figures.RemoveAt(room.Board.Figures.FindIndex(figure => figure.Id == secondAlly.Id));
        Assert.False(new EffectExecution(rules, state).Matches(condition));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 0)]
    public async Task NearbyFigureMinimumCostUsesCurrentThreatLevelAndCountsEachTargetOnce(
        int threatModifier, int expectedMarkers)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("flag-nearby-targets", "unit", Unit, RuleTiming.ActivationEnd, """
            {"type":"forEachTarget","limit":8,
             "target":{"kind":"enemy","objectKind":"figure","nearFigure":{"kind":"adjacent",
                       "objectKind":"figure","seat":"p1","minFigureCost":{"ref":"threat-level"}}},
             "operations":[{"type":"changeMarker","markerId":"flagged",
                            "delta":{"ref":"iteration.target.activationTokens"}}]}
            """);
        var package = demo with
        {
            Effects = [effect],
            Units = demo.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Figures = 1, Cost = 3 },
                "p1-unit-2" => unit with { Figures = 2, Cost = 6, ReinforceCost = 1 },
                _ => unit
            }).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board;
        board.Map = new("training-ground", "训练场", 7, 3, [".......", ".......", "......."], [], null);
        var first = NoticeFigure("first", "first-group", "p1", Unit, 0, 1);
        var second = NoticeFigure("second", "second-group", "p1", Unit, 1, 0);
        var patrol = NoticeFigure("patrol", "patrol-group", "p1", "p1-unit-2", 4, 1);
        var covered = NoticeFigure("covered", "covered-group", "p2", Enemy, 1, 1);
        var nearPatrol = NoticeFigure("near-patrol", "near-patrol-group", "p2", Enemy, 5, 1);
        var isolated = NoticeFigure("isolated", "isolated-group", "p2", Enemy, 3, 0);
        var figures = new[] { first, second, patrol, covered, nearPatrol, isolated };
        board.Figures.AddRange(figures);
        board.Groups.AddRange(figures.Select(figure =>
            new GroupView(figure.GroupId, figure.Owner, figure.UnitDefId, "演习小组", false, [figure.Id])
            { ActivationTokens = 2, ActivationsUsed = 1 }));
        ModePreset.EnsureTrackers(room);
        var levelIndex = board.Trackers.FindIndex(tracker => tracker.Id == "threat-level");
        board.Trackers[levelIndex] = board.Trackers[levelIndex] with { Value = 3 };
        board.Effects.TrackerModifiers.Add(new("threat-level", threatModifier, "round", "1"));

        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), new("flag-nearby-targets"));
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", first.Id);
        var state = new EffectContinuation(source, new(RuleTiming.ActivationEnd, "activation", null),
            new(FigureId: first.Id, Values: []));
        state.Steps.Add(new(effect.Operations[0], null));

        new EffectExecution(rules, state).Continue();

        Assert.Equal(expectedMarkers, MarkerCount(covered));
        Assert.Equal(0, MarkerCount(nearPatrol));
        Assert.Equal(0, MarkerCount(isolated));

        int MarkerCount(FigureView figure) => board.Figures.Single(item => item.Id == figure.Id).Markers?
            .Single(marker => marker.Id == "flagged").Count ?? 0;
    }

    [Fact]
    public async Task SkirmishFigureCostFiltersFriendlyTargetsBeforeSpendingAnAction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var select = Effect("support", "unit", Unit, RuleTiming.EffectActivate, """
            {"type":"choose","choiceId":"ally","required":true,"prompt":"选择友军",
             "source":{"kind":"playerChoice","objectKind":"figure","relation":"ally",
                       "lineOfSightTo":"source.figure","maxFigureCost":{"subtract":[{"ref":"source.figureCost"},1]}}}
            """, """{"type":"recover","target":{"kind":"context","selector":"choice.ally"},"resource":"damage","amount":1}""")
            with
            {
                Mode = "activated", Cost = new("action", 1),
                Conditions = new("compare")
                {
                    Ref = "source.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
                }
            };
        var room = await Create(http, token, [select], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id switch
            {
                Unit => u with { Figures = 1, Cost = 4 },
                "p1-unit-2" => u with { Figures = 2, Cost = 8, ReinforceCost = 3 },
                _ => u
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 1, 2, token);
        var created = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var ids = created.Groups[^1].FigureIds;
        for (var i = 0; i < ids.Length; i++)
            await red.Apply(new { type = "figure.move", figureId = ids[i], x = 2, y = i + 1 }, token);
        await red.Apply(new { type = "figure.adjust", figureId = ids[0], damage = 1 }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var effect = Assert.Single(view.Action.Available, option => option.Type == "effect.activate");
        var prompt = await red.Apply(new { type = "effect.activate", effectId = effect.Id }, token);
        Assert.Equal(ids.Order(), prompt.Action.Choice!.Options!.Select(o => o.Id).Order());
        var done = await red.Apply(Choose(prompt, ids[0]), token);
        Assert.Equal(0, done.Figures.Single(f => f.Id == ids[0]).Damage);
        Assert.Equal(1, done.Action.ActionsLeft);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undo.Figures.Single(f => f.Id == ids[0]).Damage);
        Assert.Equal(2, undo.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(1, null, 2, 3, true)]
    [InlineData(1, null, 2, 4, false)]
    [InlineData(1, null, 2, 5, false)]
    [InlineData(1, null, 2, null, false)]
    [InlineData(2, null, 1, null, false)]
    [InlineData(2, 2, 1, null, false)]
    [InlineData(2, 4, 1, null, true)]
    public async Task SkirmishFigureCostComparesSourceWithActualTarget(int attackers, int? sourceCost,
        int defenders, int? targetCost, bool bonus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("cost-check", "unit", Unit, RuleTiming.AttackResolve,
            """{"type":"modifyRoll","roll":"attack","field":"accuracy","delta":1}""") with
        {
            Conditions = new("compare") { Ref = "attack.target.figureCost", Operator = "lt",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figureCost" }) }
        };
        var room = await Create(http, token, [effect], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id switch
            {
                Unit => u with { Figures = attackers, Cost = attackers == 1 ? 4 : 8, ReinforceCost = sourceCost, Surges = [] },
                Enemy => u with { Figures = defenders, Cost = defenders == 1 ? 3 : 9, ReinforceCost = targetCost,
                    Health = 20, Defense = [] },
                _ => u
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var result = await red.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] } }, token);
        Assert.Equal(bonus ? 1 : 0, Assert.Single(result.Rolls).Modifiers.Accuracy);
        Assert.Empty((await red.Apply(new { type = "undo" }, token)).Rolls);
    }

    [Theory]
    [InlineData(2, true, true)]
    [InlineData(3, true, true)]
    [InlineData(4, true, false)]
    [InlineData(4, false, true)]
    [InlineData(null, true, false)]
    public async Task HighestEnemyCostComparesOnMapFiguresAtDeclaration(int? competitorCost, bool deployed, bool offered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, [
            Effect("opportunity", "card", card, RuleTiming.AttackDeclare,
                """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""") with
            {
                Source = new("card", card) { CommandResponse = "attacker" },
                Conditions = new("compare") { Ref = "attack.target.isHighestCostEnemy", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(true) }
            }
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u.Id switch
            {
                Unit => u with { Figures = 1, Cost = 12, Surges = [] },
                Enemy => u with { Figures = 1, Cost = 3, Health = 20, Defense = [] },
                "p2-unit-2" => u with { Figures = 2, Cost = 8, ReinforceCost = competitorCost },
                _ => u
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var target = await Place(red, "p2", 2, 1, token);
        var created = await red.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        if (deployed)
            await red.Apply(new { type = "figure.move", figureId = created.Groups[^1].FigureIds[0], x = 4, y = 2 }, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var id = Assert.Single(hand.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await red.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        if (offered)
        {
            Assert.Empty(view.Rolls);
            view = await red.Apply(Choose(view, "play"), token);
        }
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(offered ? 1 : 0, roll.Modifiers.Damage);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(id, Assert.Single(undo.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
    }

    [Fact]
    public async Task AttackTargetGroupCountsExposeCurrentAndInitialFigures()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var attacker = NoticeFigure("attacker", "attacker-group", "p1", Unit, 1, 1);
        var target = NoticeFigure("target", "target-group", "p2", Enemy, 3, 1);
        var companion = NoticeFigure("target-2", "target-group", "p2", Enemy, 3, 2);
        room.Board.Figures.AddRange([attacker, target, companion]);
        room.Board.Groups.AddRange([
            new("attacker-group", "p1", Unit, "演习攻击组", false, [attacker.Id]),
            new("target-group", "p2", Enemy, "演习目标组", false, [target.Id, companion.Id])
        ]);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("group-count"));
        var effect = Effect("group-count", "scenario", "supplies", RuleTiming.AttackAfter,
            "{\"type\":\"resource\",\"target\":\"p1\",\"resourceId\":\"vp-p1\",\"delta\":1}");
        var source = new ActiveEffect(effect.Id, RuleHookScope.Mission, 0, effect, "演习效果", "p1", attacker.Id);
        var state = new EffectContinuation(source,
            new(RuleTiming.AttackAfter, "attack", null),
            new(FigureId: attacker.Id, AttackId: "attack", Values: EffectRuntime.Fields(
                ("attack.target", target.Id), ("attack.targetKind", "figure"))));

        Assert.True(new EffectExecution(rules, state).Matches(new("compare")
        {
            Ref = "attack.targetGroup.inPlayCount", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(2)
        }));
        Assert.True(new EffectExecution(rules, state).Matches(new("compare")
        {
            Ref = "attack.targetGroup.initialCount", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(2)
        }));

        room.Board.Figures[room.Board.Figures.FindIndex(figure => figure.Id == companion.Id)] = companion with { Defeated = true };
        Assert.True(new EffectExecution(rules, state).Matches(new("compare")
        {
            Ref = "attack.targetGroup.inPlayCount", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(1)
        }));
        Assert.True(new EffectExecution(rules, state).Matches(new("compare")
        {
            Ref = "attack.targetGroup.initialCount", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(2)
        }));
    }

    [Fact]
    public async Task ActivationCountsCanBeReadFromSourceAndIterationTargetGroups()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var sourceFigure = NoticeFigure("source", "source-group", "p1", Unit, 1, 1);
        var targetFigure = NoticeFigure("target", "target-group", "p1", Unit, 2, 1);
        room.Board.Figures.AddRange([sourceFigure, targetFigure]);
        room.Board.Groups.AddRange([
            new("source-group", "p1", Unit, "演习来源组", false, [sourceFigure.Id])
            { ActivationTokens = 3, ActivationsUsed = 1 },
            new("target-group", "p1", Unit, "演习目标组", false, [targetFigure.Id])
            { ActivationTokens = 2, ActivationsUsed = 2 }
        ]);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("activation-counts"));
        var effect = Effect("activation-counts", "unit", Unit, RuleTiming.ActivationStart,
            "{\"type\":\"extraMovement\",\"target\":{\"kind\":\"self\"},\"points\":1}");
        var source = new ActiveEffect(effect.Id, RuleHookScope.P1, 0, effect, "演习效果", "p1", sourceFigure.Id);
        var state = new EffectContinuation(source,
            new(RuleTiming.ActivationStart, "activation", null, "p1"),
            new(FigureId: sourceFigure.Id, Values: []));
        state.Steps.Add(new(effect.Operations[0], targetFigure.Id));
        var execution = new EffectExecution(rules, state);

        Assert.True(execution.Matches(new("compare")
        {
            Ref = "source.activationTokens", Operator = "eq", Value = JsonSerializer.SerializeToElement(3)
        }));
        Assert.True(execution.Matches(new("compare")
        {
            Ref = "source.activationsUsed", Operator = "eq", Value = JsonSerializer.SerializeToElement(1)
        }));
        Assert.True(execution.Matches(new("compare")
        {
            Ref = "source.availableActivationTokens", Operator = "eq", Value = JsonSerializer.SerializeToElement(2)
        }));
        Assert.True(execution.Matches(new("compare")
        {
            Ref = "iteration.target.activationTokens", Operator = "eq", Value = JsonSerializer.SerializeToElement(2)
        }));
        Assert.True(execution.Matches(new("compare")
        {
            Ref = "iteration.target.activationsUsed", Operator = "eq", Value = JsonSerializer.SerializeToElement(2)
        }));
        Assert.True(execution.Matches(new("compare")
        {
            Ref = "iteration.target.availableActivationTokens", Operator = "eq", Value = JsonSerializer.SerializeToElement(0)
        }));
    }

    [Fact]
    public async Task ReplaceDieCanChooseAnAttackDieAndItsReplacement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("choose-die-replacement", "unit", Enemy, RuleTiming.AttackDicePool,
            """{"type":"replaceDie","pool":"attack","chooseFrom":"required","chooseTo":true}""")
            with { LogZh = "选择替换一颗攻击骰" };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "演习红方", "p1", token);
        await blue.Join(room, "演习蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var choosingFrom = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        Assert.Equal("effect", choosingFrom.Action.Choice?.Kind);
        var sourceDie = choosingFrom.Action.Choice!.Options!.First().Id;
        var choosingTo = await blue.Apply(Choose(choosingFrom, sourceDie), token);
        Assert.Equal("effect", choosingTo.Action.Choice?.Kind);
        Assert.Contains(choosingTo.Action.Choice!.Options!, option => option.Id == "strike");
        Assert.All(choosingFrom.Action.Choice.Options!.Concat(choosingTo.Action.Choice.Options!), option =>
        {
            Assert.Equal(option.Id, option.DieId);
            Assert.Null(option.DieIndex);
        });
        var rolled = await blue.Apply(Choose(choosingTo, "strike"), token);
        if (rolled.Action.Choice?.Kind == "surge")
            rolled = await blue.Apply(Choose(rolled, "finish"), token);

        Assert.Contains(Assert.Single(rolled.Rolls).Dice, die => die.Pool == "attack" && die.DieId == "strike");
    }

    [Theory]
    [InlineData("attack.strike", 2, true)]
    [InlineData("attack.aim", 0, true)]
    [InlineData("attack.aim", 1, false)]
    [InlineData("defense.guard", 1, true)]
    [InlineData("defense.strike", 0, true)]
    [InlineData("attack", 2, true)]
    public async Task DicePoolCountUsesTheCurrentPoolAndDieId(string selector, int expected, bool matches)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("swap", "unit", Enemy, RuleTiming.AttackDicePool,
                """{"type":"replaceDie","pool":"attack","from":"aim","to":"strike"}"""),
            Effect("trade", "unit", Unit, RuleTiming.AttackDicePool,
                """{"type":"removeDie","pool":"attack","selector":"strike","count":1}""",
                """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""") with
            {
                Conditions = new ConditionExpr("compare")
                {
                    Ref = $"attack.dicePool.{selector}", Operator = "eq", Value = JsonSerializer.SerializeToElement(expected)
                }
            }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        if (view.Action.Choice is { Kind: "surge" } choice)
            view = await blue.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "finish",
                seq = view.Seq, requestId = "finish-surges" }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(matches ? 1 : 2, roll.Dice.Count(die => die.Pool == "attack"));
        Assert.Equal(matches ? 1 : 0, roll.Modifiers.Damage);
    }

    [Fact]
    public async Task AttackEffectsRunMissionThenAttackerThenDefenderBeforeRolling()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Reward("defend", "unit", Unit, "p1", "防守方效果") with { Timing = [RuleTiming.AttackDeclare] },
            Reward("attack", "unit", Enemy, "p2", "攻击方效果") with { Timing = [RuleTiming.AttackDeclare] },
            Reward("mission", "scenario", "supplies", "p1", "任务效果") with { Timing = [RuleTiming.AttackDeclare] },
            Reward("before", "scenario", "supplies", "p1", "攻击声明前效果") with { Timing = [RuleTiming.AttackBeforeDeclare] },
            Effect("add-die", "unit", Enemy, RuleTiming.AttackDicePool,
                """{"type":"addDie","pool":"attack","die":"strike","count":1}""") with { LogZh = "增加一颗攻击骰" },
            Effect("remove-die", "unit", Unit, RuleTiming.AttackDicePool,
                """{"type":"removeDie","pool":"defense","selector":"guard","count":1}""") with { LogZh = "移除一颗防御骰" },
            Effect("replace-die", "unit", Enemy, RuleTiming.AttackDicePool,
                """{"type":"replaceDie","pool":"attack","from":"aim","to":"strike"}""") with { LogZh = "替换一颗攻击骰" },
            Effect("reroll-die", "unit", Enemy, RuleTiming.AttackRoll,
                """{"type":"rerollDie","pool":"attack","selector":"strike","count":1}""") with { LogZh = "重掷一颗攻击骰" },
            Effect("block", "unit", Unit, RuleTiming.DefenseResolve,
                """{"type":"modifyRoll","roll":"current","field":"block","delta":3}""") with { LogZh = "增加格挡" },
            Effect("pierce", "unit", Enemy, RuleTiming.AttackResolve,
                """{"type":"pierce","roll":"current","amount":2}""") with { LogZh = "增加穿透" }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        if (view.Action.Choice is { Kind: "surge" } choice)
            view = await blue.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "finish",
                seq = view.Seq, requestId = "finish-surges" }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(3, roll.Modifiers.Block);
        Assert.Equal(2, roll.Modifiers.Pierce);
        Assert.Equal(3, roll.Dice.Length);
        Assert.All(roll.Dice, die => Assert.Equal(("attack", "strike"), (die.Pool, die.DieId)));
        Assert.Equal(roll.Dice[0], Assert.Single(roll.Dice, die => die.Rerolled));
        var log = view.Log.Where(entry => entry.Seq == view.Seq).Skip(1).Select(entry => entry.Text).ToArray();
        Assert.Equal(new[] { "攻击声明前效果", "任务效果", "攻击方效果", "防守方效果",
            "增加一颗攻击骰", "替换一颗攻击骰", "移除一颗防御骰" }, log.Where(line => line.Contains("生效，")).Take(7).Select(EffectLogText));
        Assert.Contains(log, line => line.Contains("攻击骰") && line.Contains("防御骰"));
        Assert.Equal(new[] { "增加格挡", "增加穿透" }, log.Select(EffectLogText).Where(item => item is "增加格挡" or "增加穿透"));
        Assert.Contains(log, line => line.Contains(defender.Label) && line.Contains("格挡 + 3"));
        Assert.Contains(log, line => line.Contains(attacker.Label) && line.Contains("增加 2 点穿透"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefenderChoosesAllDiceBeforeAnEffectRerollsThem(bool finishEarly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("extra-guard", "unit", Unit, RuleTiming.AttackDicePool,
                """{"type":"addDie","pool":"defense","die":"guard","count":1}"""),
            Effect("choose-guard", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"rerollDie","pool":"defense","count":2,"choose":"optional"}""")
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        Assert.Equal("p1", view.Action.WaitingFor);
        var rolled = Assert.Single(view.Rolls);
        var indices = Enumerable.Range(0, rolled.Dice.Length).Where(index => rolled.Dice[index].Pool == "defense").ToArray();
        Assert.Equal(2, indices.Length);
        var pending = await red.View(item => item.Seq == view.Seq, token);
        Assert.Equal(new[] { indices[0].ToString(), indices[1].ToString(), "finish" },
            pending.Action.Choice!.Options!.Select(item => item.Id));

        var selecting = await red.Apply(Choose(pending, indices[1].ToString()), token);
        Assert.Equal(new[] { indices[0].ToString(), "finish" }, selecting.Action.Choice!.Options!.Select(item => item.Id));
        Assert.Equal(rolled.Dice, Assert.Single(selecting.Rolls).Dice);
        var waiting = await blue.View(item => item.Action.Choice?.OptionCount == 2 && item.Action.WaitingFor == "p1", token);
        Assert.Equal(rolled.Dice, Assert.Single(waiting.Rolls).Dice);
        var finished = await red.Apply(Choose(selecting, finishEarly ? "finish" : indices[0].ToString()), token);
        view = await blue.View(item => item.Seq == finished.Seq && item.Action.WaitingFor != "p1", token);
        if (view.Action.Choice is { Kind: "surge" })
            view = await blue.Apply(Choose(view, "finish"), token);
        var result = Assert.Single(view.Rolls);
        Assert.True(result.Applied);
        Assert.True(result.Dice[indices[1]].Rerolled);
        Assert.Equal(!finishEarly, result.Dice[indices[0]].Rerolled);
        Assert.Equal(finishEarly ? 1 : 2, result.Dice.Count(die => die.Rerolled));

        Assert.Empty((await blue.Apply(new { type = "undo" }, token)).Rolls);
    }

    [Fact]
    public async Task EffectRerollCanChooseAcrossAttackAndDefensePools()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("choose-die", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"rerollDie","pool":"attackOrDefense","count":1,"choose":"required"}""")
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        var rolled = Assert.Single(view.Rolls);
        var candidates = rolled.Dice.Select((die, index) => (die, index)).Where(item => !item.die.Rerolled).ToArray();
        var pending = await red.View(item => item.Seq == view.Seq, token);
        Assert.Equal("effect", pending.Action.Choice!.Kind);
        Assert.Equal(candidates.Select(item => item.index.ToString()),
            pending.Action.Choice!.Options!.Select(item => item.Id));

        var attackIndex = candidates.First(item => item.die.Pool == "attack").index;
        pending = await red.Apply(Choose(pending, attackIndex.ToString()), token);
        view = await blue.View(item => item.Seq == pending.Seq && item.Action.WaitingFor != "p1", token);
        if (view.Action.Choice is { Kind: "surge" })
            view = await blue.Apply(Choose(view, "finish"), token);

        var result = Assert.Single(view.Rolls);
        Assert.True(result.Applied);
        Assert.Equal(attackIndex, Array.FindIndex(result.Dice, die => die.Rerolled));
        Assert.Empty(result.Dice.Where((die, index) => index != attackIndex && die.Rerolled));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task AttackerMayAskDefenderToRerollOneDie(bool activate, int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reroll = Effect("force-reroll", "unit", Unit, RuleTiming.AttackRoll, """
            {"type":"rerollDie","pool":"defense","count":1,"choose":"required","chooseSeat":"attack.target.owner"}
            """) with
        {
            Mode = "activated",
            Conditions = new("compare")
            {
                Ref = "attack.rerollable.defense", Operator = "gt", Value = JsonSerializer.SerializeToElement(0)
            }
        };
        var room = await Create(http, token, [reroll], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Defense = Enumerable.Repeat("guard", count).ToArray() } : unit).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        await blue.Join(room, "守备队", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        Assert.Equal(new[] { "activate", "@skip" }, view.Action.Choice!.Options!.Select(item => item.Id));
        view = await red.Apply(Choose(view, activate ? "activate" : "@skip"), token);
        var pickedIndex = -1;
        if (activate && count == 1)
        {
            Assert.NotEqual("effect", view.Action.Choice?.Kind);
            pickedIndex = Array.FindIndex(Assert.Single(view.Rolls).Dice, die => die.Pool == "defense");
            Assert.Contains(view.Log, entry => entry.Text.Contains($"第 {pickedIndex + 1} 颗骰"));
        }
        else if (activate)
        {
            Assert.Equal("p2", view.Action.WaitingFor);
            Assert.Null(view.Action.Choice!.Options);
            var pending = await blue.View(item => item.Seq == view.Seq
                && item.Action.Choice?.Kind == "effect", token);
            var roll = Assert.Single(pending.Rolls);
            Assert.Equal(roll.Id, pending.Action.Choice!.RollId);
            var indices = roll.Dice.Select((die, index) => (die, index)).Where(item => item.die.Pool == "defense")
                .Select(item => item.index).ToArray();
            Assert.Equal(2, indices.Length);
            Assert.Equal(indices.Select(index => index.ToString()), pending.Action.Choice.Options!.Select(item => item.Id));
            pickedIndex = indices[1];
            var pick = Choose(pending, pickedIndex.ToString());
            Assert.Equal("choiceSeat", (await red.Do(pick, token)).Code);
            pending = await blue.Apply(pick, token);
            view = await red.View(item => item.Seq == pending.Seq, token);
        }
        if (view.Action.Choice is { Kind: "surge" })
            view = await red.Apply(Choose(view, "finish"), token);

        var result = Assert.Single(view.Rolls);
        Assert.True(result.Applied);
        Assert.Equal(pickedIndex, Array.FindIndex(result.Dice, die => die.Rerolled));
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData("select")]
    [InlineData("skip")]
    [InlineData("automatic")]
    [InlineData("no-candidate")]
    public async Task AttackRerollFlagRequiresAnActualReroll(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var defenderPlayer = Guid.NewGuid().ToString();
        var optional = mode is "select" or "skip";
        var rerolled = mode is "select" or "automatic";
        var flag = new ConditionExpr("compare")
        {
            Ref = "attack.flag.guard", Operator = "eq", Value = JsonSerializer.SerializeToElement(true)
        };
        var arguments = optional ? ""","choose":"optional","chooseSeat":"attack.target.owner" """
            : mode == "no-candidate" ? ""","selector":"missing-die" """ : "";
        string room;
        TableView view;
        string? choiceId = null;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            room = await Create(http, token, [
                Effect("offer-reroll", "unit", Unit, RuleTiming.AttackRoll,
                    $$"""{"type":"rerollDie","pool":"defense","count":1,"recordFlag":"guard"{{arguments}}}"""),
                Effect("convert-evades", "unit", Unit, RuleTiming.AttackBeforeSurges,
                    """
                    {"type":"convertRoll","pool":"defense","from":"evade","to":["block","block","evade"],
                     "count":{"ref":"attack.result.defense.evade"}}
                    """) with { Conditions = flag },
                Effect("other-source", "unit", Enemy, RuleTiming.AttackBeforeSurges,
                    """{"type":"modifyRoll","roll":"current","field":"block","delta":3}""") with { Conditions = flag }
            ], package =>
            {
                var configured = NestedAttackPackage(package);
                return configured with
                {
                    Dice = configured.Dice.Select(die => die.Id == "guard" ? die with
                    {
                        Faces = Enumerable.Repeat(new DieFace(0, 0, 0, 0, 1, 0, null), 6).ToArray()
                    } : die).ToArray(),
                    Units = configured.Units.Select(unit => unit.Id == Enemy ? unit with { Defense = ["guard"] } : unit).ToArray()
                };
            });
            await using var red = new TableSession(app);
            await using var blue = new TableSession(app, defenderPlayer);
            await red.Join(room, "巡逻队", "p1", token);
            await blue.Join(room, "守备队", "p2", token);
            var attacker = await Place(red, "p1", 1, 1, token);
            var defender = await Place(blue, "p2", 2, 1, token);
            await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
            view = await red.Apply(new
            {
                type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
                target = new { kind = "figure", id = defender.FigureIds[0] }
            }, token);
            if (optional)
            {
                Assert.Equal("p2", view.Action.WaitingFor);
                Assert.Null(view.Action.Choice!.Options);
                var pending = await blue.View(item => item.Seq == view.Seq && item.Action.Choice?.Kind == "effect", token);
                choiceId = Assert.IsType<string>(pending.Action.Choice!.Id);
            }
        }

        if (optional)
        {
            await using var restarted = new TactableApp(storage.DataPath);
            await using var defender = new TableSession(restarted, defenderPlayer);
            var pending = await defender.Connect(room, "守备队", token);
            Assert.Equal(choiceId, pending.Action.Choice!.Id);
            Assert.Equal("finish", pending.Action.Choice.Options![1].Id);
            view = await defender.Apply(Choose(pending,
                rerolled ? pending.Action.Choice.Options[0].Id : "finish"), token);
        }

        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(rerolled, Assert.Single(roll.Dice, die => die.Pool == "defense").Rerolled);
        Assert.Equal(rerolled ? 2 : 0, roll.Tally!.Block);
        Assert.Equal(1, roll.Tally.Evade);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpponentChoosesWhetherToPayDuringAttack(bool canPay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("offer-payment", "unit", Unit, RuleTiming.AttackDeclare,
            """
            {"type":"choose","choiceId":"payment","chooseSeat":"opponent","required":false,"prompt":"支付 2 点计分？",
             "source":[{"id":"pay","label":"支付","condition":{"type":"compare","ref":"vp-p2","operator":"gte","value":2}}]}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.payment","operator":"eq","value":"pay"},
             "then":[{"type":"transferScore","amount":2}],
             "else":[{"type":"modifyRoll","roll":"current","field":"damage","delta":2}]}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        await blue.Join(room, "守备队", "p2", token);
        await blue.Apply(new { type = "tracker.set", trackerId = "vp-p2", value = canPay ? 2 : 1 }, token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        if (canPay)
        {
            Assert.Equal("p2", view.Action.WaitingFor);
            Assert.Empty(view.Rolls);
            Assert.Null(view.Action.Choice!.Options);
            var pending = await blue.View(item => item.Seq == view.Seq, token);
            Assert.Equal(new[] { "pay", "@skip" }, pending.Action.Choice!.Options!.Select(item => item.Id));
            pending = await blue.Apply(Choose(pending, "pay"), token);
            view = await red.View(item => item.Seq == pending.Seq, token);
        }
        Assert.NotEqual("p2", view.Action.WaitingFor);
        if (view.Action.Choice is { Kind: "surge" })
            view = await red.Apply(Choose(view, "finish"), token);

        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(canPay ? 0 : 2, roll.Modifiers.Damage);
        Assert.Equal(canPay ? 2 : 0, view.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(canPay ? 0 : 1, view.Trackers.Single(item => item.Id == "vp-p2").Value);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(canPay ? 2 : 1, undone.Trackers.Single(item => item.Id == "vp-p2").Value);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "pay")]
    [InlineData(true, "@skip")]
    [InlineData(true, "pay", "guard")]
    [InlineData(true, null, "shield")]
    public async Task RerollCostIsOfferedOnlyWhenTheEarlierEffectLeavesACandidate(bool extraDie, string? decision,
        string? filter = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        List<EffectDef> effects = [
            Effect("initial-reroll", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"rerollDie","pool":"defense","count":1,"choose":"required"}"""),
            Effect("paid-reroll", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"rerollDie","pool":"defense","count":1,"choose":"required"}""") with
                {
                    Cost = new("vp-p1", 1) { Optional = true },
                    Conditions = new("compare")
                    {
                        Ref = filter is null ? "attack.rerollable.defense" : $"attack.rerollable.defense.die.{filter}",
                        Operator = "gt", Value = JsonSerializer.SerializeToElement(0)
                    }
                }
        ];
        if (extraDie)
            effects.Add(Effect("reserve-guard", "unit", Unit, RuleTiming.AttackDicePool,
                """{"type":"addDie","pool":"defense","die":"guard","count":1}"""));
        var room = await Create(http, token, [.. effects], package => filter is null ? package : package with
        {
            Dice = [.. package.Dice, package.Dice.Single(die => die.Id == "guard") with { Id = "shield" }],
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Defense = ["shield"] } : unit).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await red.Apply(new { type = "tracker.set", trackerId = "vp-p1", value = 2 }, token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        var pending = await red.View(item => item.Seq == view.Seq, token);
        if (extraDie)
        {
            var firstChoice = Assert.IsType<ChoiceView>(pending.Action.Choice);
            Assert.Equal(2, firstChoice.Options!.Length);
            var priorDie = filter is null ? firstChoice.Options![0].Id
                : Array.FindIndex(Assert.Single(pending.Rolls).Dice, die => die.DieId == "shield").ToString();
            pending = await red.Apply(Choose(pending, priorDie), token);
            Assert.True(Assert.Single(pending.Rolls).Dice[int.Parse(priorDie)].Rerolled);
        }
        if (decision is not null)
        {
            Assert.Equal(new[] { "pay", "@skip" }, pending.Action.Choice!.Options!.Select(item => item.Id));
            Assert.Equal(2, pending.Trackers.Single(item => item.Id == "vp-p1").Value);
            pending = await red.Apply(Choose(pending, decision), token);
        }

        Assert.NotEqual("p1", pending.Action.WaitingFor);
        // 单骰直接结算时，宣告攻击的回包已是当前局面。
        if (extraDie)
            view = await blue.View(item => item.Seq == pending.Seq && item.Action.WaitingFor != "p1", token);
        Assert.NotEqual("p1", view.Action.WaitingFor);
        if (view.Action.Choice is { Kind: "surge" })
            view = await blue.Apply(Choose(view, "finish"), token);
        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(decision == "pay" ? 2 : 1, roll.Dice.Count(die => die.Pool == "defense" && die.Rerolled));
        Assert.Equal(decision == "pay" ? 1 : 2, view.Trackers.Single(item => item.Id == "vp-p1").Value);

        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(2, "pay", true)]
    [InlineData(2, "@skip", false)]
    [InlineData(1, null, false)]
    public async Task DefenderMayPayForBlockOnDeclaration(int balance, string? option, bool paid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("guard", "unit", Unit, RuleTiming.AttackDeclare,
                """{"type":"modifyRoll","roll":"current","field":"block","delta":3}""") with
                { Mode = "replacement", Cost = new("vp-p1", 2) }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await red.Apply(new { type = "tracker.set", trackerId = "vp-p1", value = balance }, token);
        var defender = await Place(red, "p1", 1, 1, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        if (option is not null)
        {
            Assert.Equal("p1", view.Action.WaitingFor);
            Assert.Empty(view.Rolls);
            var pending = await red.View(item => item.Seq == view.Seq, token);
            Assert.Equal(new[] { "pay", "@skip" }, pending.Action.Choice!.Options!.Select(item => item.Id));
            view = await red.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice.Id, optionId = option,
                seq = pending.Seq, requestId = "guard-decision" }, token);
            view = await blue.View(item => item.Seq == view.Seq, token);
        }

        if (view.Action.Choice is { Kind: "surge" } choice)
            view = await blue.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "finish",
                seq = view.Seq, requestId = "finish-surges" }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(paid ? 3 : 0, roll.Modifiers.Block);
        Assert.Equal(paid ? balance - 2 : balance, view.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(RuleTiming.AttackSurgeResolve, false, false)]
    [InlineData(RuleTiming.AttackSurgeResolve, false, true)]
    [InlineData(RuleTiming.AttackSurgeAfter, false, false)]
    [InlineData(RuleTiming.AttackSurgeAfter, false, true)]
    [InlineData(RuleTiming.AttackSurgeResolve, true, true)]
    [InlineData(RuleTiming.AttackSurgeAfter, true, true)]
    public async Task PurchasedBlastKeepsOnlyTheSelectedBlockingEndpoint(string timing, bool massive, bool lethal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var blast = Effect("burst", "unit", Enemy, timing,
            """{"type":"blast","target":{"kind":"target"},"radius":2,"amount":1}""") with
        {
            Mode = "activated", Cost = new("surge", 1), NameZh = "范围冲击"
        };
        var mobile = Effect("flight", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"grantMobile","groupRef":"activation.groupId","duration":{"type":"round"}}""");
        var room = await Create(http, token, massive ? [blast] : [blast, mobile], package =>
        {
            // 目标移入阻挡格，右侧另有一整列阻挡格隔开半径内的第三枚棋子。
            var terrain = package.Maps[0].Terrain;
            terrain[1] = ".##.........";
            terrain[0] = terrain[2] = "..#.........";
            return package with
            {
                Units = package.Units.Select(u => u.Id == Unit
                    ? u with { Figures = 1, Health = lethal ? 2 : 3, Massive = massive } : u).ToArray(),
                Dice = package.Dice.Select(d => d with
                {
                    Faces = Enumerable.Repeat(d.Pool == "defense"
                        ? new DieFace(0, 0, 0, 0, 0, 0, null)
                        : new DieFace(1, 1, 6, 0, 0, 0, null), 6).ToArray()
                }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 0, token);
        var nearby = await Place(red, "p1", 1, 2, token);
        var behind = await Place(red, "p1", 3, 1, token);
        var attacker = await Place(blue, "p2", 0, 1, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        await red.Apply(new { type = "figure.move", figureId = defender.FigureIds[0], x = 1, y = 1 }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var offered = await blue.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] } }, token);
        var option = Assert.Single(offered.Action.Choice!.Options!, o => o.Label.Contains("范围冲击"));
        var paid = await blue.Apply(Choose(offered, option.Id), token);
        var finished = await blue.Apply(Choose(paid, "finish"), token);
        Assert.Equal(1, Assert.Single(finished.Rolls).Modifiers.SurgeSpent);
        Assert.Equal(lethal, finished.Figures.Single(f => f.Id == defender.FigureIds[0]).Defeated);
        Assert.Equal(1, finished.Figures.Single(f => f.Id == nearby.FigureIds[0]).Damage);
        Assert.Equal(0, finished.Figures.Single(f => f.Id == behind.FigureIds[0]).Damage);
    }

    [Theory]
    [InlineData(RuleTiming.AttackSurgeResolve, 0)]
    [InlineData(RuleTiming.AttackSurgeAfter, 0)]
    [InlineData(RuleTiming.AttackSurgeAfter, 20)]
    [InlineData(RuleTiming.AttackSurgeResolve, 0, true)]
    [InlineData(RuleTiming.AttackSurgeAfter, 0, true)]
    [InlineData(RuleTiming.AttackSurgeAfter, 20, true)]
    public async Task PurchasedAreaDamageUsesTheSameThresholdBeforeAndAfterAttack(string timing, int block, bool cleave = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var surge = Effect("area", "unit", Enemy, timing, cleave
            ? """{"type":"cleave","target":{"kind":"playerChoice","objectKind":"figure","relation":"enemy"},"amount":1}"""
            : """{"type":"blast","target":{"kind":"target"},"radius":1,"amount":1}""") with
        {
            Mode = "activated", Cost = new("surge", 1), NameZh = "近距追击"
        };
        var package = demo with
        {
            Id = "blast-timing",
            Dice = demo.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(die.Pool == "defense"
                    ? new DieFace(0, 0, 0, block, 0, 0, null)
                    : new DieFace(1, 2, 6, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Effects = [surge]
        };
        using var saved = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var nearby = await Place(red, "p1", 1, 2, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await blue.Apply(new { type = "figure.adjust", figureId = attacker.FigureIds[0], damage = 1 }, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var offered = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        var first = Assert.IsType<ChoiceView>(offered.Action.Choice);
        var option = Assert.Single(first.Options!, item => item.Label.Contains("近距追击"));
        var paid = await blue.Apply(new { type = "choice.resolve", choiceId = first.Id,
            optionId = option.Id, seq = offered.Seq, requestId = "purchase" }, token);
        var finished = paid;
        while (finished.Action.Choice is { } choice)
        {
            if (choice.Kind != "surge" && timing == RuleTiming.AttackSurgeAfter)
                Assert.Equal(nearby.FigureIds[0], Assert.Single(choice.Options!).Id);
            finished = await blue.Apply(Choose(finished, choice.Kind == "surge" ? "finish" : nearby.FigureIds[0]), token);
        }
        Assert.Equal(1, Assert.Single(finished.Rolls).Modifiers.SurgeSpent);
        Assert.Equal(block == 0 ? 1 : 0, finished.Figures.Single(item => item.Id == nearby.FigureIds[0]).Damage);
        var undo = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undo.Figures.Single(item => item.Id == nearby.FigureIds[0]).Damage);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(20, false)]
    [InlineData(0, true)]
    public async Task PurchasedSurgeRunsBothWindowsAndResolvesDamageAndIndependentEffects(int block, bool forceMiss)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var surge = Effect("training-blast", "unit", Enemy, RuleTiming.AttackSurgeResolve,
            """{"type":"blast","target":{"kind":"target"},"radius":1,"amount":1}""") with
        {
            Mode = "activated", Cost = new("surge", 1), TextZh = "演习爆破：对相邻目标各造成 1 点伤害。",
            LogZh = "结算演习爆破"
        };
        var applyCondition = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"applyCondition","conditionId":"stalled","target":{"kind":"target"}}""", Database.Json)!;
        var recover = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"recover","resource":"damage","amount":1,"target":{"kind":"attacker"}}""", Database.Json)!;
        EffectOp[] operations = [.. surge.Operations, applyCondition, recover];
        if (forceMiss)
        {
            var miss = JsonSerializer.Deserialize<EffectOp>(
                """{"type":"forceAttackMiss"}""", Database.Json)!;
            var independentCondition = JsonSerializer.Deserialize<EffectOp>(
                """{"type":"applyCondition","conditionId":"disoriented","target":{"kind":"target"},"requiresAttackDamage":false}""",
                Database.Json)!;
            operations = [.. operations, miss, independentCondition];
        }
        var spend = Reward("spend", "scenario", "supplies", "p1", "确认电花费") with
        {
            Timing = [RuleTiming.AttackSurgeSpend]
        };
        var after = Reward("after", "scenario", "supplies", "p2", "主目标实际受伤") with
        {
            Timing = [RuleTiming.AttackAfter],
            Conditions = new("compare") { Ref = "attack.damageSuffered", Operator = "gte", Value = JsonSerializer.SerializeToElement(1) }
        };
        var package = demo with
        {
            Id = "attack-surge-test",
            Dice = demo.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(die.Pool == "defense"
                    ? new DieFace(0, 0, 0, block, 0, 0, null)
                    : new DieFace(1, 2, 6, 0, 0, 0, null), 6).ToArray()
            }).ToArray(),
            Conditions = [.. demo.Conditions, new("disoriented", "失衡", "#8e653a")],
            Effects = [surge with { Operations = operations }, spend, after]
        };
        using var result = await http.PutAsJsonAsync($"/api/packages/{package.Id}", package, token);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        var room = await TableSession.Create(http, token, packageId: package.Id);

        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var defender = await Place(red, "p1", 1, 1, token);
        var nearby = await Place(red, "p1", 1, 2, token);
        var attacker = await Place(blue, "p2", 2, 1, token);
        await blue.Apply(new { type = "figure.adjust", figureId = attacker.FigureIds[0], damage = 1 }, token);
        await red.Apply(new { type = "activation.start", groupId = defender.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var offered = await blue.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        var first = Assert.IsType<ChoiceView>(offered.Action.Choice);
        var option = Assert.Single(first.Options!, item => item.Label == "花 1 点：演习爆破");
        Assert.Null(option.Preview);
        var purchased = await blue.Apply(new { type = "choice.resolve", choiceId = first.Id,
            optionId = option.Id, seq = offered.Seq, requestId = "purchase-blast" }, token);
        var next = Assert.IsType<ChoiceView>(purchased.Action.Choice);
        Assert.DoesNotContain(next.Options!, item => item.Id == option.Id);
        var texts = purchased.Log.Where(entry => entry.Seq == purchased.Seq).Select(entry => EffectLogText(entry.Text)).ToList();
        Assert.Contains("确认电花费", texts);
        Assert.Contains("结算演习爆破", texts);
        var effectLog = Assert.Single(purchased.Log, entry => entry.Text.StartsWith(
            $"「{purchased.Figures.Single(figure => figure.Id == attacker.FigureIds[0]).Label}」的「演习爆破」生效"));
        Assert.Equal(purchased.Seq, effectLog.Seq);
        Assert.NotNull(effectLog.BatchId);
        Assert.True(texts.IndexOf("确认电花费") < texts.IndexOf("结算演习爆破"));
        Assert.False(Assert.Single(purchased.Rolls).Applied);
        var pendingDefender = purchased.Figures.Single(item => item.Id == defender.FigureIds[0]);
        Assert.DoesNotContain("stalled", pendingDefender.Conditions);
        Assert.Equal(forceMiss, pendingDefender.Conditions.Contains("disoriented"));

        var finished = await blue.Apply(new { type = "choice.resolve", choiceId = next.Id,
            optionId = "finish", seq = purchased.Seq, requestId = "finish-surge" }, token);
        var roll = Assert.Single(finished.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.SurgeSpent);
        Assert.Equal(!forceMiss, roll.Tally!.Hit);
        Assert.Equal(forceMiss ? "effect" : null, roll.MissReason);
        if (forceMiss)
            Assert.Contains(roll.AttackDetails!, detail => detail.Contains("效果使攻击失手"));
        Assert.Contains(purchased.Log, entry => entry.Seq == purchased.Seq && entry.Text.Contains("伤害 1 → 0"));
        var dealtDamage = block == 0 && !forceMiss;
        // 命中并承伤时，攻击方也在爆破范围内，恢复后会受到 1 点伤害。
        Assert.Equal(dealtDamage ? 1 : 0, finished.Figures.Single(item => item.Id == attacker.FigureIds[0]).Damage);
        Assert.Equal(dealtDamage ? 1 : 0, finished.Figures.Single(item => item.Id == nearby.FigureIds[0]).Damage);
        var finishedDefender = finished.Figures.Single(item => item.Id == defender.FigureIds[0]);
        Assert.Equal(dealtDamage, finishedDefender.Damage > 0);
        Assert.Equal(dealtDamage, finishedDefender.Conditions.Contains("stalled"));
        Assert.Equal(forceMiss, finishedDefender.Conditions.Contains("disoriented"));
        Assert.Equal(dealtDamage, finished.Log.Any(entry => EffectLogText(entry.Text) == "主目标实际受伤"));
        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.All(undone.Figures, item => Assert.Equal(item.Id == attacker.FigureIds[0] ? 1 : 0, item.Damage));
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SurgeEffectWithRequiredCardChoiceChecksCandidatesBeforePayment(bool addCandidate, bool ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ability = Effect("training-exhaust", "unit", Unit, RuleTiming.AttackSurgeResolve, ready
            ? """{"type":"readyCard","zone":"p1-play","deck":"commanderClass","optional":true,"requireCandidate":true}"""
            : """{"type":"exhaust","zone":"p1-play","deck":"commanderClass","chooser":"p1"}""")
            with { Mode = "activated", Cost = new("surge", 1), NameZh = "演习效果" };
        var room = await Create(http, token, [ability], package => package with
        {
            Cards = [.. package.Cards, new CardDef("training-command", "演习指令", "commanderClass", 0, null, null, null)],
            Units = package.Units.Select(unit => unit.Id switch
            {
                "p1-unit-1" => unit with { Attack = new("ranged", ["aim"]) },
                "p2-unit-1" => unit with { Figures = 1 },
                _ => unit
            }).ToArray(),
            Dice = package.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(die.Pool == "defense"
                    ? new DieFace(0, 0, 0, 0, 0, 0, null)
                    : new DieFace(1, 2, 6, 0, 0, 0, null), 6).ToArray()
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(red, "p2", 2, 1, token);
        if (addCandidate)
        {
            var added = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "training-command" }, token);
            if (ready)
            {
                var card = added.Zones.SelectMany(zone => zone.Cards).Single(item => item.DefId == "training-command");
                await red.Apply(new { type = "card.exhaust", cardId = card.Id }, token);
            }
        }
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var attack = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);

        if (!addCandidate)
        {
            Assert.DoesNotContain(attack.Action.Choice!.Options!, option => option.Label == "花 1 点：演习效果");
            return;
        }

        var surge = Assert.Single(attack.Action.Choice!.Options!, option => option.Label == "花 1 点：演习效果");
        var purchased = await red.Apply(new { type = "choice.resolve", choiceId = attack.Action.Choice.Id,
            optionId = surge.Id, seq = attack.Seq, requestId = "purchase-training-effect" }, token);
        Assert.Equal("effect", purchased.Action.Choice!.Kind);
        Assert.Contains(purchased.Action.Choice.Options!, option => option.Label.Contains("演习指令"));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("controller", 1)]
    public async Task EffectOrderAtActivationKeepsUnmarkedHooksInPlace(string? orderBy, int expectedDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("hit", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"damage","target":{"kind":"self"},"amount":1}""") with
                { NameZh = "受伤", OrderBy = orderBy },
            Reward("fixed", "unit", Unit, "p1", "固定奖励"),
            Effect("heal", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}}""") with
                { NameZh = "恢复", OrderBy = orderBy }
        ]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var view = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (orderBy is not null)
        {
            Assert.Equal(2, view.Action.Choice?.OptionCount);
            var healing = Assert.Single(view.Action.Choice!.Options!, item => item.Label.Contains("恢复"));
            view = await player.Apply(Choose(view, healing.Id), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(expectedDamage, view.Figures.Single(figure => figure.Id == group.FigureIds[0]).Damage);
        Assert.Equal(1, view.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task ManualNoticeIsPrivateAndHealthExpiresWhenActivationEnds()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("health", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"modifyStat","target":{"kind":"self"},"stat":"health","delta":2,"duration":{"type":"activation"}}"""),
            new("manual", 1, new("unit", Unit), "triggered", [RuleTiming.ActivationStart], [])
                { Fallback = "manual", TextZh = "检查补给箱" }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var started = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Null(started.Action.Choice);
        var notice = Assert.Single(started.Action.Notices);
        Assert.Equal("需手动处理：检查补给箱", notice.Text);
        Assert.Contains(started.Log, entry => entry.Text == notice.Text);
        Assert.NotNull(started.Figures.Single(item => item.Id == group.FigureIds[0]).Health);
        var other = await blue.View(view => view.Seq == started.Seq, token);
        Assert.Empty(other.Action.Notices);
        Assert.DoesNotContain(other.Log, entry => entry.Text == notice.Text);

        var ended = await red.Apply(new { type = "activation.end" }, token);
        Assert.Null(ended.Figures.Single(item => item.Id == group.FigureIds[0]).Health);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(started.Figures.Single(item => item.Id == group.FigureIds[0]).Health,
            undone.Figures.Single(item => item.Id == group.FigureIds[0]).Health);
    }

    [Fact]
    public async Task MultipleTargetsResumeAfterReconnectAndRestartAndUndoTogether()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        TableView paused;
        string chosen;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            room = await Create(http, token, [
                Reward("first", "scenario", "supplies", "p1", "先记一分"),
                Effect("select", "unit", Unit, RuleTiming.ActivationStart,
                    """{"type":"modifyStat","target":{"kind":"enemy"},"stat":"health","delta":2,"duration":{"type":"round"}}"""),
                Reward("last", "unit", Unit, "p1", "选择后记一分")
            ]);
            await using var red = new TableSession(app, playerId);
            await using var blue = new TableSession(app);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var group = await Place(red, "p1", 1, 1, token);
            chosen = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
            await Place(blue, "p2", 3, 2, token);
            paused = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
            Assert.Equal(2, paused.Action.Choice!.Options!.Length);
            Assert.Equal(1, paused.Trackers.Single(item => item.Id == "vp-p1").Value);
            Assert.Equal(new ChoiceView(2), (await blue.View(view => view.Seq == paused.Seq, token)).Action.Choice! with { Source = null });
            await using var reconnected = new TableSession(app, playerId);
            Assert.Equal(paused.Action.Choice.Id, (await reconnected.Connect(room, "红方", token)).Action.Choice!.Id);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var pending = await restored.Connect(room, "红方", token);
        Assert.Equal(paused.Action.Choice!.Id, pending.Action.Choice!.Id);
        var finished = await restored.Apply(new { type = "choice.resolve", choiceId = pending.Action.Choice.Id,
            optionId = chosen, seq = pending.Seq, requestId = "resume-effect" }, token);
        Assert.Equal(paused.Seq, finished.Seq);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(2, finished.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.NotNull(finished.Figures.Single(item => item.Id == chosen).Health);

        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Activation);
        Assert.Null(undone.Figures.Single(item => item.Id == chosen).Health);
        Assert.Equal(0, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.All(undone.Log.Where(entry => entry.Seq == paused.Seq), entry => Assert.True(entry.Undone));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatChoiceRechecksAffordabilityAfterEachBranchAndFinishesTheRound(bool skip)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string prompt = "分配补给";
        var effect = Effect("distribute-supplies", "scenario", "supplies", RuleTiming.RoundEnd,
            """{"type":"resource","resourceId":"vp-p1","target":"p1","delta":3}""",
            """
            {"type":"repeatChoice","chooseSeat":"p1","prompt":"分配补给","options":[
              {"id":"spare","label":"分出一份","condition":{"type":"compare","ref":"vp-p1","operator":"gte","value":1},
               "operations":[
                 {"type":"resource","resourceId":"vp-p1","target":"p1","delta":-1},
                 {"type":"choose","choiceId":"receiver","required":true,"prompt":"确认送达","source":["confirm"]}
               ]},
              {"id":"all","label":"分出三份","condition":{"type":"compare","ref":"vp-p1","operator":"gte","value":3},
               "operations":[{"type":"resource","resourceId":"vp-p1","target":"p1","delta":-3}]}
            ]}
            """,
            """{"type":"resource","resourceId":"vp-p2","target":"p2","delta":1}""");
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "补给员", "p1", token);
        await blue.Join(room, "哨兵", "p2", token);
        var view = await red.Apply(new { type = "round.end" }, token);
        var batchSeq = view.Seq;
        Assert.Equal(1, view.Round);
        Assert.Equal(prompt, view.Action.Choice!.Prompt);
        Assert.Equal(["spare", "all", EffectRuntime.Skip], view.Action.Choice.Options!.Select(option => option.Id));
        Assert.Equal("跳过并结束选择", view.Action.Choice.Options!.Single(o => o.Id == EffectRuntime.Skip).Label);
        var otherSeat = await blue.View(snapshot => snapshot.Seq == batchSeq, token);
        Assert.Equal("p1", otherSeat.Action.WaitingFor);
        Assert.Null(otherSeat.Action.Choice!.Options);

        for (var index = 0; index < (skip ? 1 : 3); index++)
        {
            view = await Resolve(view, "spare");
            Assert.Equal("确认送达", view.Action.Choice!.Prompt);
            Assert.Equal(2 - index, Score(view, "vp-p1"));
            view = await Resolve(view, "confirm");
            if (index < 2)
                Assert.Equal(["spare", EffectRuntime.Skip], view.Action.Choice!.Options!.Select(option => option.Id));
        }
        if (skip)
            view = await Resolve(view, EffectRuntime.Skip);

        Assert.Equal(batchSeq, view.Seq);
        Assert.Equal(2, view.Round);
        Assert.Null(view.Action.Choice);
        Assert.Equal(skip ? 2 : 0, Score(view, "vp-p1"));
        Assert.Equal(1, Score(view, "vp-p2"));
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal(0, Score(undone, "vp-p1"));
        Assert.Equal(0, Score(undone, "vp-p2"));

        Task<TableView> Resolve(TableView paused, string option) => red.Apply(new
        {
            type = "choice.resolve", choiceId = paused.Action.Choice!.Id, optionId = option,
            seq = paused.Seq, requestId = Guid.NewGuid().ToString()
        }, token);

        static int Score(TableView snapshot, string id) => snapshot.Trackers.Single(tracker => tracker.Id == id).Value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public async Task MassiveInsertedMoveDisplacesOnlyOncePerRoundBoundary(bool general, bool pointsOnly = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string move = """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}""";
        const string action = """{"type":"insertAction","target":{"kind":"self"},"actionKind":"general"}""";
        const string points = """{"type":"extraMovement","target":{"kind":"self"},"points":1,"immediateOutsideActivation":true}""";
        var first = pointsOnly ? points : general ? action : move;
        var room = await Create(http, token, [
            Effect("advance", "unit", Unit, RuleTiming.RoundEnd, first, move)
                with { Timing = [RuleTiming.RoundEnd, RuleTiming.RoundStart] },
            Effect("action-count", "scenario", "supplies", RuleTiming.AfterAction,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Massive = true, Figures = 1 } : unit).ToArray()
        });

        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var mover = (await Place(red, "p1", 1, 1, token)).FigureIds[0];
        var other = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        var view = await red.Apply(new { type = "round.end" }, token);
        foreach (var round in new[] { 1, 2 })
        {
            // 同一窗口的第二次移动不能再提出。下一回合开始时应重新允许。
            Assert.Equal(round, view.Round);
            Assert.Equal("action.inserted", view.Action.Choice?.Kind);
            var moving = await red.Apply(Choose(view, $"cell:{round + 1}:1"), token);
            var waiting = await blue.View(item => item.Seq == moving.Seq &&
                item.Action.Choice?.Kind == "figure.massivePush", token);
            var option = Assert.Single(waiting.Action.Choice!.Options!,
                item => item.Cell is { Y: 1 } point && point.X == round + 2);
            var moved = await blue.Apply(Choose(waiting, option.Id), token);
            view = await red.View(item => item.Seq == moved.Seq && item.Round == 2 &&
                item.Figures.Single(piece => piece.Id == mover).X == round + 1, token);
            Assert.Equal(round + 1, view.Figures.Single(item => item.Id == mover).X);
            Assert.Equal(round + 2, view.Figures.Single(item => item.Id == other).X);
        }
        Assert.Equal(pointsOnly ? 0 : 2, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Null(view.Action.Choice);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal(1, undone.Figures.Single(item => item.Id == mover).X);
        Assert.Equal(2, undone.Figures.Single(item => item.Id == other).X);
    }

    [Fact]
    public async Task RoundEndWithoutScriptOnlyShowsStatusEndingAfterConfirmation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("closing", "unit", Unit, RuleTiming.RoundEnd,
            """{"type":"choose","choiceId":"signal","source":["left","right"],"required":true,"prompt":"选择方向"}""");
        var room = await Create(http, token, [effect], mode: "campaign");
        await using var officer = new TableSession(app);
        await officer.Join(room, "甲", "p1", token);
        await Place(officer, "p1", 1, 1, token);
        await officer.Apply(new { type = "round.end" }, token);
        var confirm = await officer.Apply(new { type = "round.statusDone", askConfirmation = true }, token);
        Assert.False(confirm.StatusEnding);
        var deploy = await officer.Apply(Choose(confirm, "continue"), token);
        Assert.False(deploy.StatusEnding);
        var pending = await officer.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("选择方向", pending.Action.Choice!.Prompt);
        Assert.True(pending.StatusEnding);
        var next = await officer.Apply(Choose(pending, "left"), token);
        Assert.Equal(2, next.Round);
        Assert.False(JsonSerializer.SerializeToElement(next, Database.Json).TryGetProperty("statusEnding", out _));
    }

    [Fact]
    public async Task RoundEndChoiceFinishesBeforeNextRoundStarts()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("end", "unit", Unit, RuleTiming.RoundEnd,
                """{"type":"modifyStat","target":{"kind":"enemy"},"stat":"health","delta":2,"duration":{"type":"round"}}""")
                with { Conditions = new("round") { Round = 1 }, LogZh = "第一轮结束效果" },
            Reward("start", "scenario", "supplies", "p1", "第二轮开始效果")
                with { Timing = [RuleTiming.RoundStart], Conditions = new("round") { Round = 2 } }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await Place(red, "p1", 1, 1, token);
        var target = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
        await Place(blue, "p2", 3, 2, token);

        var paused = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(1, paused.Round);
        Assert.Equal(2, paused.Action.Choice!.Options!.Length);
        var finished = await red.Apply(new { type = "choice.resolve", choiceId = paused.Action.Choice.Id,
            optionId = target, seq = paused.Seq, requestId = "round-end" }, token);
        Assert.Equal(2, finished.Round);
        Assert.Null(finished.Action.Choice);
        Assert.Null(finished.Figures.Single(figure => figure.Id == target).Health);
        Assert.Equal(["第一轮结束效果", "第二轮开始效果"], finished.Log
            .Select(entry => EffectLogText(entry.Text)).Where(line => line is "第一轮结束效果" or "第二轮开始效果"));
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal(0, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    public async Task RoundHealthExpiryResolvesDefeatBeforeNextRound(int damage, bool replace)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var end = Effect("boost", "unit", Unit, RuleTiming.RoundEnd,
            """{"type":"modifyStat","target":{"kind":"self"},"stat":"health","delta":2,"duration":{"type":"round"}}""",
            $$"""{"type":"damage","target":{"kind":"self"},"amount":{{damage}}}""");
        var rescue = Effect("rescue", "unit", Unit, RuleTiming.FigureBeforeDefeat,
            """{"type":"choose","choiceId":"save","source":[{"id":"yes","label":"恢复"}],"required":false,"prompt":"是否恢复"}""",
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.save","operator":"eq","value":"yes"},
             "then":[{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":2}]}]}
            """) with { Mode = "replacement" };
        var room = await Create(http, token, replace ? [end, rescue] : [end]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var id = (await Place(red, "p1", 1, 1, token)).FigureIds[0];
        await Place(blue, "p2", 3, 1, token);

        var result = await red.Apply(new { type = "round.end" }, token);
        if (replace)
        {
            Assert.Equal(1, result.Round);
            result = await red.Apply(new { type = "choice.resolve", choiceId = result.Action.Choice!.Id,
                optionId = "yes", seq = result.Seq, requestId = "recover" }, token);
        }
        Assert.Equal(2, result.Round);
        var figure = result.Figures.Single(item => item.Id == id);
        Assert.Null(figure.Health);
        Assert.Equal(damage == 3, figure.Defeated);
        if (!figure.Defeated)
            Assert.Equal(2, figure.Damage);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Round);
        Assert.Equal(0, undone.Figures.Single(item => item.Id == id).Damage);
    }

    [Fact]
    public async Task RoundStartEffectExhaustsOnlyTheSelectedDeploymentGroupAndDiscardsItsSource()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var groupTarget = new TargetSpec("playerChoice") { ObjectKind = "deploymentGroup", Tags = ["巡逻"] };
        var effect = Effect("reserve-signal", "card", card, RuleTiming.RoundStart, """
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
              "tags":["巡逻"]},"required":false,"prompt":"选择部署组"}
            """);
        var resolveGroup = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"if","condition":{"type":"compare","ref":"choice.group","operator":"eq","value":{"ref":"choice.group"}},
             "then":[{"type":"exhaustGroup","groupRef":"choice.group"},{"type":"discard","card":"source.card"}]}
            """, Database.Json)!;
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        using var saved = await http.PutAsJsonAsync("/api/packages/effect-test", package with
        {
            Id = "effect-test",
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Notes = "巡逻" } : unit).ToArray(),
            Effects = [effect with
            {
                Conditions = new("hasTargets") { Target = groupTarget },
                Operations = [.. effect.Operations, resolveGroup]
            }]
        }, token);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(token));

        var room = await TableSession.Create(http, token, packageId: "effect-test");
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var own = await Place(red, "p1", 1, 1, token);
        var first = await Place(blue, "p2", 3, 1, token);
        var second = await Place(blue, "p2", 3, 2, token);
        await blue.Apply(new { type = "group.create", unitDefId = Enemy, owner = "p2" }, token);
        var withCard = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = card }, token);
        var cardId = Assert.Single(withCard.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;

        var offer = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(new[] { first.Id, second.Id, "@skip" }.Order(),
            offer.Action.Choice!.Options!.Select(option => option.Id).Order());
        var skipped = await Resolve(offer, "@skip");
        Assert.DoesNotContain(skipped.Groups, group => group.Activated);
        Assert.Contains(skipped.Zones.Single(zone => zone.Id == "p1-play").Cards, instance => instance.Id == cardId);

        var choose = await red.Apply(new { type = "round.end" }, token);
        var finished = await Resolve(choose, second.Id);
        Assert.Equal(3, finished.Round);
        Assert.Equal(second.Id, Assert.Single(finished.Groups, group => group.Activated).Id);
        Assert.Contains(finished.Zones.Single(zone => zone.Id == "p1-discard").Cards, instance => instance.Id == cardId);
        await red.Apply(new { type = "activation.start", groupId = own.Id }, token);
        var handedOff = await red.Apply(new { type = "activation.end" }, token);
        var blueView = await blue.View(view => view.Seq == handedOff.Seq, token);
        var activation = Assert.Single(blueView.Action.Available, option => option.Type == "activation.start");
        Assert.Equal(new[] { first.Id }, activation.TargetIds);
        var denied = await blue.Do(new { type = "activation.start", groupId = second.Id }, token);
        Assert.False(denied.Ok);
        var readied = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(4, readied.Round);
        Assert.False(readied.Groups.Single(group => group.Id == second.Id).Activated);

        Task<TableView> Resolve(TableView view, string optionId) => red.Apply(new
        {
            type = "choice.resolve", choiceId = view.Action.Choice!.Id,
            optionId, seq = view.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task AttackCanDesignateDefendingGroupForItsOwnersNextActivation(
        bool alreadyActivated, bool defeated, bool exhaustAfterAttack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("mark-patrol", "unit", Unit, RuleTiming.AttackAfter,
            """{"type":"setNextActivationGroup","target":{"kind":"target"}}""");
        var room = await Create(http, token, [effect],
            package => NestedAttackPackage(package, blueHealth: defeated ? 2 : 20));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        var alternative = await Place(blue, "p2", 3, 1, token);
        if (alreadyActivated)
            await blue.Apply(new { type = "group.setActivated", groupId = defender.Id, activated = true }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var attacked = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        Assert.True(Assert.Single(attacked.Rolls).Applied);
        Assert.Null(attacked.Action.Choice);
        if (exhaustAfterAttack)
            await blue.Apply(new { type = "group.setActivated", groupId = defender.Id, activated = true }, token);
        var ended = await red.Apply(new { type = "activation.end" }, token);
        var view = await blue.View(item => item.Seq == ended.Seq, token);
        var expected = alreadyActivated || defeated || exhaustAfterAttack ? alternative.Id : defender.Id;
        Assert.Equal(new[] { expected },
            Assert.Single(view.Action.Available, item => item.Type == "activation.start").TargetIds);
        if (expected == defender.Id)
            Assert.False((await blue.Do(new { type = "activation.start", groupId = alternative.Id }, token)).Ok);
        var started = await blue.Apply(new { type = "activation.start", groupId = expected }, token);
        Assert.Equal(expected, started.Activation!.GroupId);
        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(new[] { expected },
            Assert.Single(undone.Action.Available, item => item.Type == "activation.start").TargetIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OpponentChoosesTheirNextRegularActivationAndCanProceedIfGroupIsUnavailable(bool exhaustChosen)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("choose-patrol", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"chooseNextActivationGroup","chooseSeat":"opponent","prompt":"选择下一组"}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var source = await Place(red, "p1", 1, 1, token);
        var first = await Place(blue, "p2", 3, 1, token);
        var chosen = await Place(blue, "p2", 3, 2, token);
        var spent = await Place(blue, "p2", 3, 3, token);
        await blue.Apply(new { type = "group.setActivated", groupId = spent.Id, activated = true }, token);
        await blue.Apply(new { type = "group.create", unitDefId = Enemy, owner = "p2" }, token);

        var started = await red.Apply(new { type = "activation.start", groupId = source.Id }, token);
        var offered = await blue.View(view => view.Seq == started.Seq, token);
        Assert.Null(started.Action.Choice!.Options);
        Assert.Equal(new[] { first.Id, chosen.Id }.Order(),
            offered.Action.Choice!.Options!.Select(option => option.Id).Order());
        var choose = Choose(offered, chosen.Id);
        Assert.Equal("choiceSeat", (await red.Do(choose, token)).Code);
        await blue.Apply(choose, token);

        if (exhaustChosen)
            await blue.Apply(new { type = "group.setActivated", groupId = chosen.Id, activated = true }, token);

        var handedOff = await red.Apply(new { type = "activation.end" }, token);
        var turn = await blue.View(view => view.Seq == handedOff.Seq, token);
        var expected = exhaustChosen ? first.Id : chosen.Id;
        Assert.Equal(new[] { expected },
            Assert.Single(turn.Action.Available, option => option.Type == "activation.start").TargetIds);
        if (!exhaustChosen)
        {
            var refused = await blue.Do(new { type = "activation.start", groupId = first.Id }, token);
            Assert.False(refused.Ok);
        }

        var activation = await blue.Apply(new { type = "activation.start", groupId = expected }, token);
        Assert.Equal(expected, activation.Activation!.GroupId);

        var undone = await blue.Apply(new { type = "undo" }, token);
        var next = Assert.Single(undone.Action.Available, option => option.Type == "activation.start");
        Assert.Equal(new[] { expected }, next.TargetIds);
    }

    [Fact]
    public async Task DeploymentGroupChoiceCanSelectAnActivatedRegularGroupAtRoundEnd()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("repair-patrol", "scenario", "supplies", RuleTiming.RoundEnd, """
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
              "deploymentState":"deployed","unitRank":"regular","seat":"p1"},"required":false,"prompt":"选择巡逻组"}
            """);
        var recover = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"forEachTarget","target":{"kind":"ally","sameGroupAs":"choice.group"},"limit":16,
              "operations":[{"type":"recover","resource":"damage","amount":1}]}
            """, Database.Json)!;
        var room = await Create(http, token, [effect with { Operations = [.. effect.Operations, recover] }], package =>
        {
            var unit = package.Units.First(item => item.Id == Unit) with { Notes = "巡逻", Rank = "regular" };
            return package with
            {
                Units = [.. package.Units.Select(item => item.Id == Unit ? unit : item),
                    unit with { Id = "patrol-elite", Rank = "elite" },
                    unit with { Id = "patrol-unrated", Rank = null }]
            };
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var regular = await Place(player, "p1", 1, 1, token);
        await PlaceOther("patrol-elite", 2);
        await PlaceOther("patrol-unrated", 3);
        await player.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
        await player.Apply(new { type = "figure.adjust", figureId = regular.FigureIds[0], damage = 1 }, token);
        await player.Apply(new { type = "activation.start", groupId = regular.Id }, token);
        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.True(ended.Groups.Single(group => group.Id == regular.Id).Activated);

        var waiting = await player.Apply(new { type = "round.end" }, token);
        Assert.Equal([regular.Id, "@skip"], waiting.Action.Choice!.Options!.Select(option => option.Id));
        var resolved = await player.Apply(new
        {
            type = "choice.resolve", choiceId = waiting.Action.Choice.Id, optionId = regular.Id,
            seq = waiting.Seq, requestId = "repair-patrol"
        }, token);
        Assert.Equal(0, resolved.Figures.Single(figure => figure.Id == regular.FigureIds[0]).Damage);

        async Task PlaceOther(string unitDefId, int x)
        {
            var created = await player.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token);
            await player.Apply(new { type = "figure.move", figureId = created.Groups[^1].FigureIds[0], x, y = 1 }, token);
        }
    }

    [Fact]
    public async Task DeploymentGroupChoiceCanSelectAnOpenStagingGroup()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("choose-open-group", "scenario", "supplies", RuleTiming.ActivationStart, """
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice",
              "objectKind":"deploymentGroup","deploymentState":"open"},"required":false,"prompt":"选择开放组"}
            """);
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var active = await Place(red, "p1", 1, 1, token);
        var open = await red.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
        var openGroup = open.Groups.Single(group => group.Id != active.Id);

        var choice = await red.Apply(new { type = "activation.start", groupId = active.Id }, token);

        Assert.Equal([openGroup.Id, "@skip"], choice.Action.Choice!.Options!.Select(option => option.Id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, true, true)]
    public async Task SurgeDeploymentChoiceUsesTheRemainingBudgetAndPlacementRules(bool reinforce, bool choosePoint,
        bool rectangular = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var costKind = reinforce ? "reinforce" : "deploy";
        var groupFilter = choosePoint ? costKind + "AtPoint" : costKind;
        var pickPoint = choosePoint ? "true" : "false";
        var deploymentState = reinforce ? "deployed" : "open";
        var ability = Effect("training-reserve", "unit", Unit, RuleTiming.AttackSurgeSpend, $$"""
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice","objectKind":"deploymentGroup",
              "deploymentState":"{{deploymentState}}","surgeDeployment":"{{groupFilter}}"},
             "required":true,"prompt":"选择演习增援组"}
            """) with { Mode = "activated", Cost = new("surge", 1), NameZh = "演习增援" };
        var deploy = JsonSerializer.Deserialize<EffectOp>($$"""
            {"type":"deployWithSurge","groupRef":"choice.group","costKind":"{{costKind}}",
             "chooseDeploymentPoint":{{pickPoint}}}
            """, Database.Json)!;
        var repeat = Effect("repeat-training-surge", "unit", Unit, RuleTiming.AttackBeforeDeclare, """
            {"type":"modifySurgeUses","amount":1}
            """);
        var repeatDeployment = !reinforce && !choosePoint;
        var surges = repeatDeployment ? 5 : 3;
        EffectDef[] effects = repeatDeployment
            ? [ability with { Operations = [.. ability.Operations, deploy] }, repeat]
            : [ability with { Operations = [.. ability.Operations, deploy] }];
        var room = await Create(http, token, effects, package =>
        {
            var training = package.Units.Single(unit => unit.Id == Unit);
            return package with
            {
                Units = [.. package.Units.Select(unit => unit.Id == Unit ? unit with
                {
                    Figures = 1, Attack = new("ranged", ["aim"]), Surges = []
                } : unit),
                    training with { Id = "reserve-crew", Name = "后备小队", Figures = 2, Cost = 3, ReinforceCost = 3,
                        Size = rectangular ? new(2, 1) : training.Size },
                    training with { Id = "costly-crew", Name = "重装小队", Figures = 2,
                        Cost = surges + 1, ReinforceCost = surges + 1 },
                    training with { Id = "oversized-crew", Name = "大型小队", Figures = 1, Cost = 3,
                        Size = new(package.Maps[0].Width + 1, 1) }],
                Scenarios = choosePoint ? package.Scenarios.Select(scenario => scenario with
                {
                    Zones = scenario.Zones.Select(zone => zone.Seat == "p1" ? zone with { Cells = [[0, 3], [0, 6]] } : zone)
                        .ToArray()
                }).ToArray() : package.Scenarios,
                Dice = package.Dice.Select(die => die with
                {
                    Faces = Enumerable.Repeat(die.Id == "aim"
                        ? new DieFace(0, surges, 6, 0, 0, 0, null) : new DieFace(0, 0, 0, 0, 0, 0, null), 6).ToArray()
                }).ToArray()
            };
        }, mode: "campaign");
        await using var commander = new TableSession(app);
        await using var hero = new TableSession(app);
        await commander.Join(room, "指挥员", "p1", token);
        await hero.Join(room, "巡查员", "p2", token);
        var target = await Place(hero, "p2", 2, 1, token);
        var attacker = await Place(commander, "p1", 1, 1, token);
        GroupView? otherTarget = null;
        GroupView? repeatedAttacker = null;
        if (repeatDeployment)
        {
            otherTarget = await Place(hero, "p2", 5, 1, token);
            var repeatedView = await commander.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
            repeatedAttacker = Assert.Single(repeatedView.Groups,
                group => group.Owner == "p1" && group.Id != attacker.Id);
            await commander.Apply(new { type = "figure.move", figureId = repeatedAttacker.FigureIds[0], x = 1, y = 2 }, token);
        }
        var eligible = await AddCrew("reserve-crew", 3);
        await AddCrew("costly-crew", 5);
        if (!reinforce)
            await AddCrew("oversized-crew", 7);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = 9 }, token);
        await hero.Apply(new { type = "activation.start", groupId = target.Id }, token);
        await hero.Apply(new { type = "activation.end" }, token);
        await commander.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var attack = await commander.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        var surge = Assert.Single(attack.Action.Choice!.Options!, option => option.Label == "花 1 点：演习增援");
        var choice = await commander.Apply(Choose(attack, surge.Id), token);
        Assert.Equal(eligible.Id, Assert.Single(choice.Action.Choice!.Options!).Id);
        var finished = await commander.Apply(Choose(choice, eligible.Id), token);
        if (choosePoint)
        {
            Assert.Equal(["cell:0:3", "cell:0:6"], finished.Action.Choice!.Options!.Select(option => option.Id));
            Assert.DoesNotContain(finished.Figures, figure => figure.GroupId == eligible.Id && figure.X == 0 && figure.Y == 6);
            finished = await commander.Apply(Choose(finished, "cell:0:6"), token);
            if (rectangular)
            {
                var options = finished.Action.Choice!.Options!;
                Assert.Contains(options, o => o is { Id: "cell:0:6", W: 2, H: 1 });
                var turned = Assert.Single(options, o => o is { Id: "cell:0:6:turn", W: 1, H: 2 });
                finished = await commander.Apply(Choose(finished, turned.Id), token);
                Assert.Contains(finished.Figures, f => f.GroupId == eligible.Id && f is { X: 0, Y: 6, W: 1, H: 2 });
            }
            Assert.Contains(finished.Figures, figure => figure.GroupId == eligible.Id && figure.X == 0 && figure.Y == 6);
        }
        Assert.Equal(9, finished.Trackers.Single(tracker => tracker.Id == "threat").Value);
        Assert.All(finished.Figures.Where(figure => figure.GroupId == eligible.Id),
            figure => Assert.True(figure.X.HasValue && !figure.Defeated));
        var roll = Assert.Single(finished.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(3, roll.Modifiers.SurgeSpent);
        if (repeatDeployment)
        {
            Assert.DoesNotContain(finished.Action.Choice?.Options ?? [],
                option => option.Label == "花 1 点：演习增援");
            await commander.Apply(new { type = "activation.end" }, token);
            await hero.Apply(new { type = "activation.start", groupId = otherTarget!.Id }, token);
            await hero.Apply(new { type = "activation.end" }, token);
            await commander.Apply(new { type = "activation.start", groupId = repeatedAttacker!.Id }, token);
            var repeatedAttack = await commander.Apply(new
            {
                type = "attack.declare", attackerFigureId = repeatedAttacker.FigureIds[0],
                target = new { kind = "figure", id = target.FigureIds[0] }
            }, token);
            Assert.DoesNotContain(repeatedAttack.Action.Choice?.Options ?? [],
                option => option.Label == "花 1 点：演习增援");
        }

        async Task<GroupView> AddCrew(string unitDefId, int x)
        {
            var view = await commander.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token);
            var group = Assert.Single(view.Groups, item => item.UnitDefId == unitDefId);
            if (reinforce)
            {
                await commander.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
                await commander.Apply(new { type = "figure.move", figureId = group.FigureIds[1], x, y = 2 }, token);
                await commander.Apply(new { type = "figure.defeat", figureId = group.FigureIds[1] }, token);
            }
            return group;
        }
    }

    [Fact]
    public async Task SingleTimingCardEffectsShareChoicesPerCardInstance()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "training-brief";
        var select = Effect("select-route", "card", card, RuleTiming.ActivationStart, """
            {"type":"choose","choiceId":"route","source":["north","south"],"required":true,
             "remember":"card","prompt":"选择演习路线"}
            """);
        var exhaust = Effect("finish-north-route", "card", card, RuleTiming.ActivationEnd, """
            {"type":"if","condition":{"type":"compare","ref":"source.cardChoice.route",
              "operator":"eq","value":"north"},"then":[{"type":"exhaust","card":"source.card"}]}
            """);
        var room = await Create(http, token, [select, exhaust], package => package with
        {
            Cards = [.. package.Cards, new CardDef(card, "演习简报", "commanderClass", 0, null, null, null)]
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        await player.Apply(new { type = "card.add", zoneId = "p1-play", defId = card, count = 2 }, token);
        var opening = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal("effect", opening.Action.Choice!.Kind);
        var next = await player.Apply(Choose(opening, "north"), token);
        Assert.Equal("effect", next.Action.Choice!.Kind);
        var selected = await player.Apply(Choose(next, "south"), token);
        Assert.Null(selected.Action.Choice);

        var ended = await player.Apply(new { type = "activation.end" }, token);
        var briefs = ended.Zones.Single(zone => zone.Id == "p1-play").Cards.Where(item => item.DefId == card).ToArray();
        Assert.Equal(2, briefs.Length);
        Assert.Single(briefs, item => item.Exhausted);
    }

    [Fact]
    public async Task DeploymentGroupChoiceHonorsCostLimitAndPersistsForTheTask()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("remembered-deployment", "scenario", "supplies", RuleTiming.ActivationStart,
            """
            {"type":"choose","choiceId":"group","source":{"kind":"playerChoice",
              "objectKind":"deploymentGroup","deploymentState":"open","seat":"p1"},
              "required":true,"maxCost":2,"remember":"task","prompt":"选择部署组"}
            """) with
        {
            Timing = [RuleTiming.ActivationStart, RuleTiming.ActivationEnd]
        };
        var room = await Create(http, token, [effect], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Cost = 2 },
                Enemy => unit with { Cost = 5 },
                _ => unit
            }).ToArray()
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var active = await Place(player, "p1", 1, 1, token);
        var affordable = await player.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
        var affordableId = affordable.Groups.Last(group => group.Id != active.Id).Id;
        var expensive = await player.Apply(new { type = "group.create", unitDefId = Enemy, owner = "p1" }, token);
        var expensiveId = expensive.Groups.Last(group => group.Id != affordableId).Id;

        var choice = await player.Apply(new { type = "activation.start", groupId = active.Id }, token);
        Assert.Equal([affordableId], choice.Action.Choice!.Options!.Select(option => option.Id));
        var selected = await player.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Action.Choice.Id, optionId = affordableId,
            seq = choice.Seq, requestId = "remember-deployment"
        }, token);
        Assert.Null(selected.Action.Choice);

        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.Null(ended.Action.Choice);
        Assert.DoesNotContain(ended.Action.Available, option => option.TargetIds?.Contains(expensiveId) == true);
    }

    [Fact]
    public async Task FigureChoiceHonorsUnitCostLimit()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("figure-cost-limit", "scenario", "supplies", RuleTiming.ActivationStart,
            """
            {"type":"choose","choiceId":"figure","source":{"kind":"enemy","objectKind":"figure"},
             "required":true,"maxCost":2,"prompt":"选择目标"}
            """) with { Hint = new("Choose", "指定增援费用不超过 2 点的敌方单位。") };
        var room = await Create(http, token, [effect], package => package with
        {
            Units = [.. package.Units.Select(unit => unit.Id == Enemy
                ? unit with { Id = "affordable-enemy", Cost = 5, ReinforceCost = 2 }
                : unit),
                package.Units.Single(unit => unit.Id == Enemy) with { Id = "costly-enemy", Cost = 5, ReinforceCost = 3 }]
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var source = await red.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
        var actor = source.Groups[^1];
        await red.Apply(new { type = "figure.move", figureId = actor.FigureIds[0], x = 1, y = 1 }, token);
        var affordable = await blue.Apply(new { type = "group.create", unitDefId = "affordable-enemy", owner = "p2" }, token);
        var affordableFigure = affordable.Figures.First(figure => figure.GroupId == affordable.Groups[^1].Id);
        await blue.Apply(new { type = "figure.move", figureId = affordableFigure.Id, x = 4, y = 1 }, token);
        var expensive = await blue.Apply(new { type = "group.create", unitDefId = "costly-enemy", owner = "p2" }, token);
        var expensiveFigure = expensive.Figures.First(figure => figure.GroupId == expensive.Groups[^1].Id);
        await blue.Apply(new { type = "figure.move", figureId = expensiveFigure.Id, x = 5, y = 1 }, token);

        var choice = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);

        Assert.Contains("增援费用不超过 2 点", choice.Action.Choice!.Prompt);
        Assert.Equal([affordableFigure.Id], choice.Action.Choice!.Options!.Select(option => option.Id));
    }

    [Fact]
    public async Task ExtraActionCountsTowardRemainingActionsAndKeepsItsRestriction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("action", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"extraAction","target":{"kind":"self"},"actionKind":"attack"}""")
        ]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(0, started.Action.ActionIndex);
        Assert.Equal(3, started.Action.ActionsLeft);
        await player.Apply(new { type = "action.move" }, token);
        var moved = await player.Apply(new { type = "action.move" }, token);
        Assert.Equal(2, moved.Action.ActionIndex);
        Assert.Equal(1, moved.Action.ActionsLeft);
        Assert.Equal("剩余行动不能用于此操作", moved.Action.Available.Single(option => option.Type == "move").Reason);
        Assert.Equal("剩余行动不能用于此操作", (await player.Do(new { type = "action.move" }, token)).Error);
    }

    [Fact]
    public async Task InsertedMoveAndAttackResumeAcrossSeatsAndRestartInOneUndoBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var bluePlayer = Guid.NewGuid().ToString();
        string room, defender, attacker, choiceId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            room = await Create(http, token, [
                Effect("insert", "unit", Unit, RuleTiming.ActivationStart, """
                    {"type":"sequence","operations":[
                        {"type":"insertAction","target":{"kind":"enemy","objectKind":"figure"},"actionKind":"move","points":1},
                        {"type":"insertAction","target":{"kind":"enemy","objectKind":"figure"},"actionKind":"attack",
                            "attackTarget":{"kind":"self"},"attack":{"type":"ranged","dice":["aim"],"rerolls":0},"surges":[]}
                    ]}
                    """),
                // 此用例检查原激活的恢复，固定格挡以免随机伤害击败原激活者。
                Effect("keep-defender", "unit", Unit, RuleTiming.DefenseResolve,
                    """{"type":"modifyRoll","roll":"current","field":"block","delta":10}""")
            ]);
            await using var red = new TableSession(app);
            await using var blue = new TableSession(app, bluePlayer);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var group = await Place(red, "p1", 1, 1, token);
            defender = group.FigureIds[0];
            attacker = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
            var active = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
            Assert.Null(active.Action.Choice!.Id);
            var pending = await blue.View(view => view.Seq == active.Seq, token);
            Assert.Equal("action.inserted", pending.Action.Choice!.Kind);
            Assert.DoesNotContain(pending.Action.Choice.Options!, option => option.Id == "cell:5:1");
            choiceId = pending.Action.Choice.Id!;
            Assert.Equal("choiceSeat", (await red.Do(Choose(pending, "cell:2:1"), token)).Code);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var player = new TableSession(restarted, bluePlayer);
        var restored = await player.Connect(room, "蓝方", token);
        Assert.Equal(choiceId, restored.Action.Choice!.Id);
        var moved = await player.Apply(Choose(restored, "cell:2:1"), token);
        Assert.Equal((2, 1), (Position(moved).X, Position(moved).Y));
        var finished = await player.Apply(Choose(moved, "attack"), token);
        for (var step = 0; finished.Action.Choice is { } choice && step < 8; step++)
            finished = await player.Apply(Choose(finished, choice.Options!.Last().Id), token);

        Assert.Null(finished.Action.Choice);
        Assert.Equal(restored.Seq, finished.Seq);
        Assert.Contains(finished.Rolls, roll => roll.Applied && roll.AttackerFigureId == attacker && roll.Target?.Id == defender);
        var insertedAttack = Assert.Single(finished.Rolls, roll => roll.AttackerFigureId == attacker);
        Assert.True(insertedAttack.Measure!.Ranged);
        Assert.Equal("aim", Assert.Single(insertedAttack.Dice, die => die.Pool == "attack").DieId);
        Assert.Equal(defender, finished.Activation!.FigureId);
        Assert.Equal(2, finished.Activation.ActionsLeft);
        Assert.All(finished.Groups, group => Assert.Equal(0, group.ActivationsUsed));

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Null(undone.Activation);
        Assert.Empty(undone.Rolls);
        Assert.Equal((3, 1), (Position(undone).X, Position(undone).Y));

        FigureView Position(TableView view) => view.Figures.Single(figure => figure.Id == attacker);
    }

    [Theory]
    [InlineData(RuleTiming.MoveAction, 2, true)]
    [InlineData(RuleTiming.MoveAction, 4, false)]
    [InlineData(RuleTiming.AttackDeclare, 2, true)]
    public async Task DeclarationCanOfferAnEnemyResponseWithBonusSurge(string timing, int moverX, bool canRespond)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = package.Cards[0];
        var target = timing == RuleTiming.MoveAction
            ? """{"kind":"context","selector":"movement.figure","relation":"enemy"}"""
            : """{"kind":"attacker","relation":"enemy"}""";
        var effect = Effect("cover-response", "card", card.Id, timing, $$"""
            {"type":"extraAttack","attacker":{"kind":"self"},"target":{{target}},
             "requireCandidate":true,"attack":{"type":"melee","dice":["strike"]},"attackModifiers":{"surge":1}
            }
            """) with
        {
            Cost = new("marker", 1) { Marker = new("charge", Card: "source.card"), Optional = true }
        };
        package = NestedAttackPackage(package, redHealth: 20, blueHealth: 20) with { Effects = [effect] };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        var mover = NoticeFigure("mover", "moving-group", "p1", Unit, moverX, 1);
        var holder = NoticeFigure("holder", "hero-group", "p2", Enemy, 1, 1);
        room.Board.Figures.AddRange([mover, holder]);
        room.Board.Groups.AddRange([
            new(mover.GroupId, "p1", Unit, "行动组", false, [mover.Id]),
            new(holder.GroupId, "p2", Enemy, "支援组", false, [holder.Id]) { HeroId = "hero" }
        ]);
        room.Board.Zones.Add(new("p2-hero-hero", "p2", "play", "演习牌区", "all", [
            new CardView("support", card.Id, true, false) { HeroId = "hero", Markers = [new("charge", "充能", 1)] }
        ]));
        var batch = new RuleBatch("move");
        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        if (timing == RuleTiming.MoveAction)
            EffectRuntime.AfterOperation(rules, "action.move", default, new(mover.GroupId, "p1", mover.Id, 1, []));
        else
            EffectRuntime.Enqueue(rules, RuleTiming.AttackDeclare, "attack",
                new("p1", mover.Id, AttackId: "attack", Values: EffectRuntime.Fields(("attack.target", "other"),
                    ("attack.targetKind", "token"))));
        rules.Drain();

        Assert.Equal(1, Charges());
        if (!canRespond)
        {
            Assert.Null(batch.Choice);
            Assert.Empty(room.Board.Rolls);
            return;
        }
        Assert.Equal("p2", batch.Choice?.Seat);
        Assert.Equal(moverX, room.Board.Figures.Single(figure => figure.Id == mover.Id).X);
        rules.Resolve("pay");
        rules.Drain();
        Assert.Equal("attack.confirm", batch.Choice?.Kind);
        rules.Resolve("attack");
        rules.Drain();
        Assert.Equal("surge", batch.Choice?.Kind);
        Assert.Equal("p2", batch.Choice?.Seat);
        rules.Resolve("finish");
        rules.Drain();

        Assert.Null(batch.Choice);
        Assert.Equal(0, Charges());
        var roll = Assert.Single(room.Board.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(holder.Id, roll.AttackerFigureId);
        Assert.Equal(mover.Id, roll.Target?.Id);
        Assert.Equal(1, roll.Modifiers.Surge);

        int Charges() => room.Board.Zones.Single(zone => zone.Id == "p2-hero-hero").Cards[0].Markers?
            .Sum(marker => marker.Count) ?? 0;
    }

    [Theory]
    [InlineData(4, false, false)]
    [InlineData(2, true, false)]
    [InlineData(2, false, true)]
    [InlineData(2, false, false)]
    public async Task FollowUpAttackExhaustsItsSourceOnlyAfterConfirmation(
        int targetX, bool exhausted, bool skip)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = demo.Cards[0];
        var effect = Effect("follow-up", "card", card.Id, RuleTiming.AttackAfter, """
            {"type":"extraAttack","attacker":{"kind":"attacker"},"requireCandidate":true,
             "attack":{"type":"melee","dice":["strike"]},"attackModifiers":{"surge":1}}
            """,
            """{"type":"applyCondition","conditionId":"stun","target":{"kind":"attacker"}}""") with
        {
            Cost = new() { Exhaust = true, Optional = true }
        };
        var package = NestedAttackPackage(demo) with
        {
            Effects = [effect],
            Conditions = [.. demo.Conditions, new("stun", "眩晕", "#8866aa")]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package) with { Mode = "campaign" };
        var attacker = NoticeFigure("attacker", "attacking-group", "p1", Unit, 1, 1);
        var target = NoticeFigure("target", "target-group", "p2", Enemy, targetX, 1);
        room.Board.Figures.AddRange([attacker, target]);
        room.Board.Groups.AddRange([
            new(attacker.GroupId, "p1", Unit, "攻击组", false, [attacker.Id]),
            new(target.GroupId, "p2", Enemy, "防守组", false, [target.Id])
        ]);
        var play = room.Board.Zones.Single(zone => zone.Id == "p1-play");
        play.Cards.Add(new("follow-up-card", card.Id, true, exhausted));
        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var batch = new RuleBatch("attack");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new("p1", attacker.Id, AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.attacker", attacker.Id), ("attack.target", target.Id),
                ("attack.targetKind", "figure"))));
        rules.Drain();

        Assert.Equal(exhausted, play.Cards[0].Exhausted);
        if (targetX == 4 || exhausted)
        {
            Assert.Null(batch.Choice);
            Assert.Empty(room.Board.Rolls);
            return;
        }
        Assert.Equal("横置此牌并使用", batch.Choice?.Options.Single(option => option.Id == "pay").Label);
        rules.Resolve(skip ? EffectRuntime.Skip : "pay");
        rules.Drain();
        if (skip)
        {
            Assert.Null(batch.Choice);
            Assert.False(play.Cards[0].Exhausted);
            Assert.Empty(room.Board.Rolls);
            return;
        }
        Assert.True(play.Cards[0].Exhausted);
        if (batch.Choice?.Kind == "attack.target")
        {
            rules.Resolve(target.Id);
            rules.Drain();
        }
        Assert.Equal("attack.confirm", batch.Choice?.Kind);
        rules.Resolve("attack");
        rules.Drain();
        Assert.Equal("surge", batch.Choice?.Kind);
        Assert.DoesNotContain("stun", FigureDamage.RequireFigure(room.Board, attacker.Id).Conditions ?? []);
        rules.Resolve("finish");
        rules.Drain();

        Assert.Null(batch.Choice);
        Assert.True(Assert.Single(room.Board.Rolls).Applied);
        Assert.Contains("stun", FigureDamage.RequireFigure(room.Board, attacker.Id).Conditions ?? []);
    }

    [Theory]
    [InlineData(2, "holder", true)]
    [InlineData(4, "holder", false)]
    [InlineData(2, "bystander", false)]
    public async Task HeldWeaponCanCounterWithItsOwnInstanceAfterItsHolderDefends(
        int attackerX, string targetId, bool canCounter)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var weapon = package.Cards[0] with
        {
            ItemCategory = "weapon", Weapon = new(new("melee", ["strike"]))
        };
        var alternative = package.Cards[1] with
        {
            ItemCategory = "weapon", Weapon = new(new("ranged", ["aim"]))
        };
        var effect = Effect("counter-response", "card", weapon.Id, RuleTiming.AttackAfter, """
            {"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"attacker"},
             "requireCandidate":true,"weapon":"source.card"}
            """) with
        {
            Mode = "activated",
            Source = new("card", weapon.Id) { WeaponScope = "holderDefense" },
            Cost = new() { Strain = 2 }
        };
        package = NestedAttackPackage(package, redHealth: 20, blueHealth: 20);
        package = package with
        {
            Cards = [weapon, alternative, .. package.Cards.Skip(2)],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray(),
            Effects = [effect]
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package) with { Mode = "campaign" };
        var attacker = NoticeFigure("attacker", "attacking-group", "p1", Unit, attackerX, 1);
        var holder = NoticeFigure("holder", "hero-group", "p2", Enemy, 1, 1);
        var bystander = NoticeFigure("bystander", "other-group", "p2", Enemy, 1, 2);
        room.Board.Figures.AddRange([attacker, holder, bystander]);
        room.Board.Groups.AddRange([
            new(attacker.GroupId, "p1", Unit, "攻击组", false, [attacker.Id]),
            new(holder.GroupId, "p2", Enemy, "防守组", false, [holder.Id]) { HeroId = "hero" },
            new(bystander.GroupId, "p2", Enemy, "其他组", false, [bystander.Id])
        ]);
        room.Board.Zones.Add(new("p2-hero-hero", "p2", "play", "演习牌区", "all", [
            new CardView("counter-weapon", weapon.Id, true, false) { OwnedCardId = "counter-owned" },
            new CardView("other-weapon", alternative.Id, true, false) { OwnedCardId = "other-owned" }
        ]));
        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var batch = new RuleBatch("attack");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new("p1", attacker.Id, AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.attacker", attacker.Id), ("attack.target", targetId),
                ("attack.targetKind", "figure"))));
        rules.Drain();

        Assert.Equal(0, room.Board.Figures.Single(figure => figure.Id == holder.Id).Strain);
        if (!canCounter)
        {
            Assert.Null(batch.Choice);
            Assert.Empty(room.Board.Rolls);
            return;
        }
        Assert.Equal("p2", batch.Choice?.Seat);
        rules.Resolve("activate");
        rules.Drain();
        Assert.Equal("attack.confirm", batch.Choice?.Kind);
        Assert.Empty(room.Board.Rolls);
        rules.Resolve("attack");
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(2, room.Board.Figures.Single(figure => figure.Id == holder.Id).Strain);
        var roll = Assert.Single(room.Board.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(holder.Id, roll.AttackerFigureId);
        Assert.Equal(attacker.Id, roll.Target?.Id);
        Assert.Equal("strike", Assert.Single(roll.Dice, die => die.Pool == "attack").DieId);
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare, 2, true, 2)]
    [InlineData(RuleTiming.AttackDeclare, 4, false, 2)]
    [InlineData(RuleTiming.AttackAfter, 2, true, 0)]
    [InlineData(RuleTiming.AttackAfter, 2, false, 2)]
    public async Task CounterAttackChecksTheOriginalAttackerAndLimitsEachUnitPerChain(
        string timing, int blueX, bool canCounter, int damage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();

        // 两个训练单位都有同一个反击窗口，各自用完一次后才恢复原攻击。
        EffectDef Counter(string unit) => Effect($"counter-{unit}", "unit", unit, timing,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"attacker"},"requireCandidate":true}
            """) with
        {
            Mode = "activated",
            Limits = new() { OncePerAttackChain = true },
            Conditions = timing == RuleTiming.AttackAfter
                ? JsonSerializer.Deserialize<ConditionExpr>("""
                    {"type":"all","all":[
                      {"type":"compare","ref":"attack.target","operator":"eq","value":{"ref":"source.figure"}},
                      {"type":"compare","ref":"attack.damageSuffered","operator":"eq","value":0}]}
                    """, Database.Json)
                : new("compare")
                {
                    Ref = "attack.target", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
                }
        };

        var room = await Create(http, token, [Counter(Unit), Counter(Enemy)], package =>
        {
            var configured = NestedAttackPackage(package, redHealth: 20, blueHealth: 20);
            return configured with
            {
                Dice = damage > 0 ? configured.Dice : configured.Dice.Select(die => die.Pool == "defense"
                    ? die : die with { Faces = Enumerable.Repeat(new DieFace(0, 0, 6, 0, 0, 0, null), 6).ToArray() }).ToArray(),
                Units = configured.Units.Select(unit => unit.Id == Enemy && blueX == 4
                    ? unit with { Attack = unit.Attack with { Type = "melee" } } : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        if (blueX == 4)
            await Place(red, "p1", blueX, 2, token);
        var blueId = (await Place(blue, "p2", blueX, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var result = await red.Do(new
        {
            type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
        }, token);
        Assert.True(result.Ok, result.Error);

        if (!canCounter)
        {
            var resolved = await red.View(view => view.Seq == result.Seq && view.Rolls.Any(roll => roll.Applied), token);
            Assert.Null(resolved.Action.Choice);
            var roll = Assert.Single(resolved.Rolls);
            Assert.Equal(redId, roll.AttackerFigureId);
            Assert.True(roll.DamageSuffered > 0);
            return;
        }

        var first = await blue.View(view => view.Seq == result.Seq && view.Action.Choice?.Kind == "effect", token);
        var accepted = await blue.Apply(Choose(first, "activate"), token);
        var second = await red.View(view => view.Seq == accepted.Seq && view.Action.Choice?.Kind == "effect", token);
        var finished = await red.Apply(Choose(second, "activate"), token);
        Assert.All(finished.Rolls, roll => Assert.True(roll.Applied));
        Assert.Null(finished.Action.Choice);
        Assert.Equal(new[] { redId, blueId, redId }, finished.Rolls.Select(roll => roll.AttackerFigureId));
        Assert.Equal(1, finished.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare)]
    [InlineData(RuleTiming.AttackRoll)]
    public async Task NestedAttackResumesAfterRestartAndAfterAttackChoice(string timing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var redPlayer = Guid.NewGuid().ToString();
        var bluePlayer = Guid.NewGuid().ToString();
        string room, redId, blueId, choiceId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            room = await Create(http, token, [
                Effect("counter", "unit", Enemy, timing, """
                    {"type":"sequence","operations":[
                        {"type":"recordAttackFlag","key":"counter"},
                        {"type":"extraAttack","attacker":{"kind":"self"},"weapon":"ranged","storeAs":"counter"},
                        {"type":"if","condition":{"type":"compare","ref":"counter.damageSuffered","operator":"eq","value":4},
                         "then":[{"type":"resource","target":"p2","resourceId":"vp-p2","delta":2}]}
                    ]}
                    """) with
                    {
                        Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p1") }
                    },
                Effect("follow-up", "unit", Enemy, RuleTiming.AttackAfter,
                    """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""") with
                    {
                        Mode = "activated",
                        Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p2") }
                    },
                Effect("confirm-defense", "unit", Unit, RuleTiming.DefenseResolve,
                    """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":9}""") with
                    {
                        Mode = "activated",
                        Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p1") }
                    },
                Effect("recorded-counter", "unit", Enemy, RuleTiming.AttackAfter,
                    """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":4}""") with
                    {
                        Conditions = new("compare")
                        {
                            Ref = "attack.flag.counter", Operator = "eq", Value = JsonSerializer.SerializeToElement(true)
                        }
                    },
                Effect("action-complete", "scenario", "supplies", RuleTiming.AfterAction,
                    """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
            ], package => NestedAttackPackage(package));
            await using var red = new TableSession(app, redPlayer);
            await using var blue = new TableSession(app, bluePlayer);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var redGroup = await Place(red, "p1", 1, 1, token);
            redId = redGroup.FigureIds[0];
            await Place(red, "p1", 2, 2, token);
            blueId = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
            await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
            var pending = await red.Apply(new
            {
                type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
            }, token);
            Assert.Equal(1, pending.Action.ActionsLeft);
            Assert.Equal(blueId, pending.Action.Choice?.Attack?.AttackerFigureId);
            Assert.Equal(new ChoiceView(2) { WaitText = "选攻击目标" }, pending.Action.Choice! with { Attack = null });
            if (timing == RuleTiming.AttackRoll)
                Assert.False(Assert.Single(pending.Rolls).Applied);
            else
                Assert.Empty(pending.Rolls);
            var choosing = await blue.View(view => view.Seq == pending.Seq, token);
            Assert.Equal("attack.target", choosing.Action.Choice!.Kind);
            choiceId = choosing.Action.Choice.Id!;
            Assert.Equal("choiceSeat", (await red.Do(Choose(choosing, "0"), token)).Code);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var redAgain = new TableSession(restarted, redPlayer);
        await using var blueAgain = new TableSession(restarted, bluePlayer);
        await redAgain.Connect(room, "红方", token);
        var restored = await blueAgain.Connect(room, "蓝方", token);
        Assert.Equal(choiceId, restored.Action.Choice!.Id);
        var afterCounter = await blueAgain.Apply(Choose(restored, "0"), token);
        Assert.Equal("effect", afterCounter.Action.Choice!.Kind);
        var counter = Assert.Single(afterCounter.Rolls, roll => roll.AttackerFigureId == blueId);
        Assert.Equal(counter.Id, afterCounter.Action.Choice.RollId);
        var watchingCounter = await redAgain.View(view => view.Rolls.Any(roll => roll.Id == counter.Id && roll.Applied),
            token);
        Assert.Equal(new ChoiceView(2) { RollId = counter.Id }, watchingCounter.Action.Choice! with { Source = null });
        Assert.True(counter.Applied);
        Assert.Equal(blueId, counter.AttackerFigureId);
        Assert.Equal(redId, counter.Target!.Id);
        Assert.Equal(0, afterCounter.Trackers.Single(item => item.Id == "vp-p2").Value);

        var resumed = await blueAgain.Apply(Choose(afterCounter, "activate"), token);
        var original = await redAgain.View(view => view.Action.Choice is { Kind: "effect", RollId: not null }, token);
        var originalRoll = Assert.Single(original.Rolls, roll => roll.AttackerFigureId == redId);
        Assert.Equal(originalRoll.Id, original.Action.Choice!.RollId);
        Assert.Equal(new ChoiceView(2) { RollId = originalRoll.Id }, resumed.Action.Choice! with { Source = null });
        Assert.False(originalRoll.Applied);
        Assert.Equal(0, original.Trackers.Single(item => item.Id == "vp-p1").Value);
        var completed = await redAgain.Apply(Choose(original, "@skip"), token);
        Assert.Null(completed.Action.Choice);
        Assert.Equal(restored.Seq, completed.Seq);
        Assert.Equal(timing == RuleTiming.AttackRoll ? new[] { redId, blueId } : new[] { blueId, redId },
            completed.Rolls.Select(roll => roll.AttackerFigureId));
        Assert.All(completed.Rolls, roll => Assert.True(roll.Applied));
        foreach (var kind in new[] { "attack.primary", "attack.result" })
            Assert.Equal(new[] { counter.Id, originalRoll.Id },
                completed.Log.Where(line => line.Kind == kind).Select(line => line.RollId));
        Assert.Equal(4, completed.Figures.Single(figure => figure.Id == redId).Damage);
        Assert.Equal(4, completed.Figures.Single(figure => figure.Id == blueId).Damage);
        Assert.Equal(1, completed.Action.ActionsLeft);
        Assert.Equal(1, completed.Trackers.Single(item => item.Id == "vp-p1").Value);
        Assert.Equal(7, completed.Trackers.Single(item => item.Id == "vp-p2").Value);

        var undone = await redAgain.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.Equal(2, undone.Action.ActionsLeft);
        Assert.All(undone.Figures, figure => Assert.Equal(0, figure.Damage));
        Assert.All(undone.Trackers.Where(item => item.Id.StartsWith("vp-")), item => Assert.Equal(0, item.Value));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(1, 0, "p2")]
    [InlineData(3, 2, "p2")]
    [InlineData(4, 4, "p2")]
    [InlineData(4, 0, "p2")]
    [InlineData(1, 1, "p1")]
    public async Task SkirmishStrainAllowsAttackerToDiscardBeforeResolvingDamage(int deckCount, int discarded, string? upgradeSeat = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var upgrade = new CardDef("pressure", "压制", "upgrade", 1, null, null, null)
            { SkirmishUpgrade = new(null, "regular") { DoubleEnemyStrainDiscard = true } };
        var cost = upgradeSeat == "p2" ? 2 : 1;
        var room = await Create(http, token, [
            Effect("defensive-pressure", "unit", Enemy, RuleTiming.AttackDeclare,
                """{"type":"strain","amount":2,"target":{"kind":"attacker"}}""")
        ], package => NestedAttackPackage(package, redHealth: 2) with { Cards = [.. package.Cards, upgrade] });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var attackerId = attacker.FigureIds[0];
        var defenderId = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        if (upgradeSeat is not null)
            await (upgradeSeat == "p1" ? red : blue).Apply(new { type = "card.add", zoneId = $"{upgradeSeat}-play", defId = "pressure" }, token);
        var cards = new[] { "p1-card-01", "p1-card-02", "p1-card-03", "p1-card-04" }.Take(deckCount).ToArray();
        foreach (var defId in cards)
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attackerId, target = new { kind = "figure", id = defenderId }
        }, token);

        if (deckCount >= cost)
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            var options = Enumerable.Range(1, Math.Min(deckCount / cost, 2)).Select(n => (n * cost).ToString()).Append("@skip");
            Assert.Equal(options, choice.Options!.Select(option => option.Id));
            Assert.All(view.Zones.Single(zone => zone.Id == "p1-deck").Cards, card => Assert.Null(card.DefId));
            Assert.Empty(view.Rolls);
            Assert.Equal(0, view.Figures.Single(figure => figure.Id == attackerId).Damage);
            var watching = await blue.View(item => item.Action.Choice?.OptionCount == choice.OptionCount, token);
            Assert.Equal(new ChoiceView(choice.OptionCount) { Source = choice.Source }, watching.Action.Choice);
            var pick = Choose(view, discarded == 0 ? "@skip" : discarded.ToString());
            Assert.Equal("choiceSeat", (await blue.Do(pick, token)).Code);
            view = await red.Apply(pick, token);
        }

        Assert.Null(view.Action.Choice);
        var after = view.Figures.Single(figure => figure.Id == attackerId);
        Assert.Equal(discarded / cost == 1 ? 1 : 0, after.Damage);
        Assert.Equal(0, after.Strain);
        Assert.Equal(discarded == 0, after.Defeated);
        Assert.Equal(discarded == 0 ? 0 : 1, view.Rolls.Count);
        var opponent = await blue.View(item => item.Seq == view.Seq && item.Action.Choice is null, token);
        Assert.Equal(cards.Take(discarded), opponent.Zones.Single(zone => zone.Id == "p1-discard").Cards.Select(card => card.DefId));
        Assert.Equal(deckCount - discarded, opponent.Zones.Single(zone => zone.Id == "p1-deck").Count);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(deckCount, undone.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.Empty(undone.Zones.Single(zone => zone.Id == "p1-discard").Cards);
        Assert.False(undone.Figures.Single(figure => figure.Id == attackerId).Defeated);
        Assert.Equal(0, undone.Figures.Single(figure => figure.Id == attackerId).Damage);
    }

    [Theory]
    [InlineData(4, 0, 1)]
    [InlineData(5, 1, 1)]
    [InlineData(9, 1, 0)]
    public async Task AttackEffectsCompareDamageOnTheirSourceFigure(int damage, int extraSurge, int extraDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("reserve-power", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"attack","field":"surge","delta":1}""") with
            {
                Conditions = new("compare")
                {
                    Ref = "source.damage", Operator = "gte", Value = JsonSerializer.SerializeToElement(5)
                }
            },
            Effect("stable-output", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""") with
            {
                Conditions = new("compare")
                {
                    Ref = "source.damage", Operator = "lt", Value = JsonSerializer.SerializeToElement(9)
                }
            }
        ], package => NestedAttackPackage(package, redHealth: 12));
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var attackers = await Place(player, "p1", 1, 1, token);
        var attackerId = attackers.FigureIds[0];
        var defenderId = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        await player.Apply(new { type = "figure.adjust", figureId = attackerId, damage }, token);
        await player.Apply(new { type = "activation.start", groupId = attackers.Id }, token);

        var view = await player.Apply(new
        {
            type = "attack.declare", attackerFigureId = attackerId, target = new { kind = "figure", id = defenderId }
        }, token);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(extraSurge, roll.Modifiers.Surge);
        Assert.Equal(extraDamage, roll.Modifiers.Damage);
    }

    [Theory]
    [InlineData(2, true, 1)]
    [InlineData(4, true, 0)]
    [InlineData(4, false, 1)]
    public async Task AttackConditionChecksTheRequestedTargetBeforeApplyingEffects(
        int targetX, bool requireSpecificTarget, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("check-counter", "unit", Enemy, RuleTiming.AttackDeclare,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("canAttack")
            {
                Ref = "source.figure", TargetRef = requireSpecificTarget ? "attack.attacker" : null
            }
        };
        package = package with
        {
            Effects = [effect],
            Units = package.Units.Select(unit => unit.Id == Enemy
                ? unit with { Attack = new AttackDef("melee", ["strike"]) } : unit).ToArray()
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        room.Board.Figures.AddRange([
            NoticeFigure("counter", "counter-group", "p2", Enemy, 1, 1),
            NoticeFigure("attacker", "attacker-group", "p1", Unit, targetX, 1),
            NoticeFigure("alternative", "alternative-group", "p1", Unit, 1, 2)
        ]);
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackDeclare, "attack", new(FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.attacker", "attacker"), ("attack.target", "counter"),
                ("attack.targetKind", "figure"))));
        rules.Drain();

        Assert.Equal(expected, Assert.Single(rules.Board.Trackers).Value);
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare)]
    [InlineData(RuleTiming.AttackRoll)]
    public async Task NestedAttackCanDefeatOriginalAttackerWithoutRefundingAction(string timing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("lethal-counter", "unit", Enemy, timing,
                """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"attacker"}}""") with
                {
                    Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p1") }
                },
            Effect("original-miss", "scenario", "supplies", RuleTiming.AttackAfter,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":3}""") with
                {
                    Conditions = new("compare") { Ref = "attack.hit", Operator = "eq", Value = JsonSerializer.SerializeToElement(false) }
                },
            Effect("original-action", "scenario", "supplies", RuleTiming.AfterAction,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
        ], package => NestedAttackPackage(package, redHealth: 3));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
        }, token);
        var finished = await blue.View(v => v.Seq == pending.Seq, token);
        Assert.Null(finished.Action.Choice);
        Assert.True(finished.Figures.Single(figure => figure.Id == redId).Defeated);
        Assert.Equal(0, finished.Figures.Single(figure => figure.Id == blueId).Damage);
        Assert.True(Assert.Single(finished.Rolls, roll => roll.AttackerFigureId == blueId).Applied);
        if (timing == RuleTiming.AttackRoll)
        {
            var interrupted = Assert.Single(finished.Rolls, roll => roll.AttackerFigureId == redId);
            Assert.True(interrupted.Applied);
            Assert.False(interrupted.Tally!.Hit);
            Assert.Equal(0, interrupted.Tally.NetDamage);
        }
        else
            Assert.DoesNotContain(finished.Rolls, roll => roll.AttackerFigureId == redId);
        Assert.Equal(4, finished.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare)]
    [InlineData(RuleTiming.AttackRoll)]
    public async Task NestedAttackRecalculatesOriginalRange(string timing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("counter", "unit", Enemy, timing,
                """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"attacker"}}""") with
                {
                    Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p1") }
                },
            Effect("retreat", "unit", Unit, RuleTiming.AttackAfter,
                """{"type":"move","target":{"kind":"self"},"destination":{"x":0,"y":1},"points":1}""") with
                {
                    Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p2") }
                }
        ], package =>
        {
            var configured = NestedAttackPackage(package);
            return configured with
            {
                Dice = configured.Dice.Select(die => die.Pool == "defense" ? die : die with
                {
                    Faces = die.Faces.Select(face => face with { Accuracy = die.Id == "aim" ? 1 : 0 }).ToArray()
                }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
        }, token);

        var finished = await blue.View(v => v.Seq == pending.Seq, token);
        Assert.Null(finished.Action.Choice);
        var original = Assert.Single(finished.Rolls, roll => roll.AttackerFigureId == redId);
        Assert.True(original.Applied);
        Assert.Equal(2, original.Measure!.Distance);
        Assert.False(original.Tally!.Hit);
        Assert.Equal(4, finished.Figures.Single(figure => figure.Id == redId).Damage);
        Assert.Equal(0, finished.Figures.Single(figure => figure.Id == blueId).Damage);
    }

    [Theory]
    [InlineData("@skip", false, true)]
    [InlineData("yes", false, false)]
    [InlineData("yes", true, true)]
    public async Task RoundEndScoringWaitsForActualRecovery(string answer, bool blocked, bool defeated)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effects = new List<EffectDef>
        {
            Effect("pulse", "unit", Enemy, RuleTiming.RoundEnd,
                """{"type":"damage","target":{"kind":"enemy","range":1},"amount":3}""",
                """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":4}"""),
            Effect("rescue", "unit", Unit, RuleTiming.FigureBeforeDefeat,
                """{"type":"choose","choiceId":"save","source":[{"id":"yes","label":"恢复"}],"required":false,"prompt":"是否恢复"}""",
                """
                {"type":"if","condition":{"type":"compare","ref":"choice.save","operator":"eq","value":"yes"},
                 "then":[{"type":"recover","resource":"damage","target":{"kind":"self"},"amount":2}]}
                """),
            Effect("bonus", "unit", Enemy, RuleTiming.FigureDefeated,
                """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""")
        };
        if (blocked)
            effects.Add(Effect("block", "unit", Unit, RuleTiming.DamageRecoverCheck,
                """{"type":"blockDamageRecovery"}""") with { Mode = "passive" });
        var room = await Create(http, token, [.. effects], package => NestedAttackPackage(package, redHealth: 3));
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var id = (await Place(red, "p1", 1, 1, token)).FigureIds[0];
        await Place(blue, "p2", 2, 1, token);
        var pending = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(0, pending.Trackers.Single(t => t.Id == "vp-p2").Value);
        var view = await red.Apply(Choose(pending, answer), token);
        Assert.Equal(defeated, view.Figures.Single(f => f.Id == id).Defeated);
        Assert.Equal(defeated ? 5 : 4, view.Trackers.Single(t => t.Id == "vp-p2").Value);
    }

    [Fact]
    public async Task DamageWaitsForLastAttackAndDefeatBeforeScoring()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("charge", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"damage","target":{"kind":"enemy","range":1},"amount":3}""",
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}"""),
            Effect("defeat-bonus", "unit", Unit, RuleTiming.FigureDefeated,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":5}"""),
            Effect("last-attack", "unit", Enemy, RuleTiming.FigureBeforeDefeat,
                """{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"ranged"}"""),
            Effect("check-score", "unit", Unit, RuleTiming.AttackDeclare,
                """{"type":"choose","choiceId":"report","source":[{"id":"ok","label":"继续"}],"required":true,"prompt":"核对得分"}""")
        ], package => NestedAttackPackage(package, blueHealth: 3));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var start = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var confirmed = await blue.View(v => v.Seq == start.Seq, token);
        var pending = await red.View(v => v.Seq == confirmed.Seq, token);
        Assert.Equal(0, pending.Trackers.Single(t => t.Id == "vp-p1").Value);
        var finished = await red.Apply(Choose(pending, "ok"), token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(blueId, Assert.Single(finished.Rolls).AttackerFigureId);
        Assert.True(finished.Figures.Single(f => f.Id == blueId).Defeated);
        Assert.Equal(6, finished.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task FigureCanAttackBeforeItsPendingDefeat()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("last-attack", "unit", Enemy, RuleTiming.FigureBeforeDefeat,
                """{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"ranged"}"""),
            Effect("response-to-retaliation", "unit", Unit, RuleTiming.AttackDeclare,
                """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"attacker"}}""") with
                {
                    Conditions = new("compare") { Ref = "attack.seat", Operator = "eq", Value = JsonSerializer.SerializeToElement("p2") }
                }
        ], package => NestedAttackPackage(package, blueHealth: 3));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var pending = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
        }, token);
        var retaliation = await blue.View(v => v.Seq == pending.Seq, token);
        var finished = await red.View(v => v.Seq == retaliation.Seq, token);
        Assert.Null(finished.Action.Choice);
        Assert.Equal(new[] { redId, redId, blueId }, finished.Rolls.Select(roll => roll.AttackerFigureId));
        Assert.All(finished.Rolls, roll => Assert.True(roll.Applied));
        Assert.Equal(4, finished.Figures.Single(figure => figure.Id == redId).Damage);
        Assert.True(finished.Figures.Single(figure => figure.Id == blueId).Defeated);
        Assert.Equal(1, finished.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    public async Task ConsecutiveAttacksUseTheActualFirstTarget(bool exclude, bool defeated, bool alternateTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var first = Effect("linked-attacks", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},
             "attack":{"type":"melee","dice":["strike"]},"storeAs":"first"}
            """);
        var followUp = JsonSerializer.Deserialize<EffectOp>(exclude
            ? """{"type":"extraAttack","attacker":{"kind":"self"},"excludeTargetRef":"first.target"}"""
            : """
              {"type":"extraAttack","attacker":{"kind":"self"},
               "target":{"kind":"context","selector":"first.target"}}
              """, Database.Json)!;
        var effect = first with
        {
            Mode = "activated",
            Cost = new("action", 1) { CountsAsAttack = true },
            Operations = [.. first.Operations, followUp]
        };
        var room = await Create(http, token, [effect],
            package => NestedAttackPackage(package, blueHealth: defeated ? 2 : 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var firstTarget = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var otherTarget = alternateTarget ? (await Place(red, "p2", 1, 2, token)).FigureIds[0] : null;
        var table = await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var option = Assert.Single(table.Action.Available, item => item.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        if (alternateTarget)
        {
            Assert.Equal("attack.target", table.Action.Choice!.Kind);
            table = await red.Apply(Choose(table, table.Action.Choice.Options![0].Id), token);
        }
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var choiceOption = choice.Options!.FirstOrDefault(item => item.Id == "finish") ?? choice.Options![0];
            table = await red.Apply(Choose(table, choiceOption.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.Equal(firstTarget, table.Rolls[0].Target?.Id);
        Assert.Single(table.Rolls[0].Dice, die => die.Pool == "attack");
        var expectedSecond = exclude ? otherTarget : defeated ? null : firstTarget;
        Assert.Equal(expectedSecond is null ? 1 : 2, table.Rolls.Count);
        if (expectedSecond is not null)
            Assert.Equal(expectedSecond, table.Rolls[1].Target?.Id);
        Assert.DoesNotContain(table.Action.Available, item => item.Type == "effect.activate"
            || item.Type == "attack" && item.Enabled);
    }

    [Theory]
    [InlineData("attack", 2)]
    [InlineData("@skip", 1)]
    public async Task AlliedFollowUpAttackCanBeDeclined(string response, int attacks)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("shared-attack", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"storeAs":"first"}
            """);
        var followUp = JsonSerializer.Deserialize<EffectOp>(
            """
            {"type":"extraAttack","attacker":{"kind":"ally","range":3},
             "target":{"kind":"context","selector":"first.target"},"optional":true}
            """, Database.Json)!;
        effect = effect with
        {
            Mode = "activated",
            Cost = new("action", 1) { CountsAsAttack = true },
            Operations = [.. effect.Operations, followUp]
        };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package, blueHealth: 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var allyGroup = await Place(red, "p1", 1, 2, token);
        var targetId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var option = Assert.Single(table.Action.Available, item => item.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.Single(table.Rolls);
        Assert.Equal("effect", table.Action.Choice!.Kind);
        Assert.Contains(table.Action.Choice.Options!, item => item.Id == "@skip");
        table = await red.Apply(Choose(table, response), token);
        Assert.Null(table.Action.Choice);
        Assert.Equal(attacks, table.Rolls.Count);
        Assert.All(table.Rolls, roll => Assert.Equal(targetId, roll.Target?.Id));
        if (attacks == 2)
            Assert.Equal(allyGroup.FigureIds[0], table.Rolls[1].AttackerFigureId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedAttackTargetOwnerChoosesOrder(bool skipFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("joint-strike", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"choose","choiceId":"ally","source":{"kind":"ally","objectKind":"figure"},
             "required":true,"prompt":"选择另一位攻击者"}
            """,
            """
            {"type":"choose","choiceId":"target","source":{"kind":"enemy","objectKind":"figure",
                "attackableBy":["source.figure","choice.ally"]},"required":true,"prompt":"选择共同目标"}
            """,
            """
            {"type":"choose","choiceId":"order","chooseSeat":"choice.target.owner","required":true,
             "prompt":"选择攻击顺序","source":["来源先攻","友军先攻"]}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.order","operator":"eq","value":"友军先攻"},
             "then":[
                {"type":"extraAttack","attacker":{"kind":"context","selector":"choice.ally"},
                 "target":{"kind":"context","selector":"choice.target"},"optional":true,"storeAs":"first"},
                {"type":"if","condition":{"type":"compare","ref":"first.performed","operator":"eq","value":true},
                 "then":[{"type":"extraAttack","attacker":{"kind":"self"},"optional":true,
                          "target":{"kind":"context","selector":"choice.target"},
                          "attackModifiers":{"clearDefenseDice":true}}],
                 "else":[{"type":"extraAttack","attacker":{"kind":"self"},"optional":true,
                          "target":{"kind":"context","selector":"choice.target"}}]}
             ]}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var room = await Create(http, token, [effect], package =>
        {
            var configured = NestedAttackPackage(package, blueHealth: 20);
            return configured with
            {
                Units = configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Attack = unit.Attack with { Type = "melee" } } : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "巡逻队", "p1", token);
        await blue.Join(room, "守备队", "p2", token);
        var source = await Place(red, "p1", 1, 1, token);
        var ally = await Place(red, "p1", 3, 1, token);
        var target = await Place(blue, "p2", 2, 1, token);
        await Place(blue, "p2", 1, 2, token);

        var view = await red.Apply(new { type = "activation.start", groupId = source.Id }, token);
        var option = Assert.Single(view.Action.Available, item => item.Type == "effect.activate"
            && item.Id.Contains(source.FigureIds[0], StringComparison.Ordinal));
        view = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        view = await red.Apply(Choose(view, ally.FigureIds[0]), token);
        Assert.Equal(target.FigureIds[0], Assert.Single(view.Action.Choice!.Options!).Id);
        view = await red.Apply(Choose(view, target.FigureIds[0]), token);
        Assert.Equal("p2", view.Action.WaitingFor);
        Assert.Null(view.Action.Choice!.Options);
        var order = await blue.View(item => item.Seq == view.Seq
            && item.Action.Choice?.Prompt == "选择攻击顺序", token);
        Assert.Equal("choiceSeat", (await red.Do(Choose(order, "友军先攻"), token)).Code);
        order = await blue.Apply(Choose(order, "友军先攻"), token);
        view = await red.View(item => item.Seq == order.Seq
            && item.Action.Choice?.Prompt == "要不要进行这次攻击？", token);
        view = await red.Apply(Choose(view, skipFirst ? "@skip" : "attack"), token);
        view = await red.Apply(Choose(view, "attack"), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(skipFirst ? 1 : 2, view.Rolls.Count);
        Assert.All(view.Rolls, roll => Assert.Equal(target.FigureIds[0], roll.Target?.Id));
        Assert.Equal(skipFirst ? source.FigureIds[0] : ally.FigureIds[0], view.Rolls[0].AttackerFigureId);
        Assert.Contains(view.Rolls[0].Dice, die => die.Pool == "defense");
        if (!skipFirst)
        {
            Assert.Equal(source.FigureIds[0], view.Rolls[1].AttackerFigureId);
            Assert.DoesNotContain(view.Rolls[1].Dice, die => die.Pool == "defense");
        }
    }

    [Fact]
    public async Task GroupRoundLimitChecksBothAttackCandidatesBeforeCharging()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("squad-support", "unit", Unit, RuleTiming.EffectActivate, """
            {"type":"extraAttack","requireCandidate":true,
             "attacker":{"kind":"ally","objectKind":"figure","sameGroupAs":"source.figure","excludeRef":"source.figure"},
             "target":{"kind":"enemy","objectKind":"figure","anchor":"source.figure","lineOfSight":true}}
            """) with
        {
            Mode = "activated",
            Cost = new("action", 1),
            Limits = new() { PerRoundPerGroup = 1 },
            Conditions = new("compare")
            {
                Ref = "source.figure", Operator = "eq", Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
            }
        };
        var package = NestedAttackPackage(demo, blueHealth: 20);
        package = package with
        {
            Effects = [effect],
            Units = package.Units.Select(unit => unit.Id == Unit
                ? unit with { Attack = new("melee", ["strike"]) } : unit).ToArray()
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        var board = room.Board;
        var caller = NoticeFigure("caller", "squad-a", "p1", Unit, 1, 0);
        var ally = NoticeFigure("ally", "squad-a", "p1", Unit, 1, 1);
        var otherCaller = NoticeFigure("other-caller", "squad-b", "p1", Unit, 3, 1);
        var otherAlly = NoticeFigure("other-ally", "squad-b", "p1", Unit, 2, 2);
        var enemy = NoticeFigure("enemy", "enemy-squad", "p2", Enemy, 2, 1);
        board.Figures.AddRange([caller, ally, otherCaller, otherAlly, enemy]);
        board.Groups.AddRange(board.Figures.GroupBy(figure => figure.GroupId).Select(group =>
            new GroupView(group.Key, group.First().Owner, group.First().UnitDefId, "演习小组", false,
                group.Select(figure => figure.Id).ToArray())));
        board.Map = new("training-ground", "训练场", 6, 3, ["......", "......", "......"], [], null);

        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        void Begin(FigureView figure) => board.Activation = new(figure.GroupId, "p1", figure.Id, 2, []);
        ActionOptionView[] Options() => EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();
        void Use(string id)
        {
            var batch = new RuleBatch(RoomState.NewId());
            var rules = new RuleBatchContext(room, board, "p1", null, hooks, batch);
            EffectRuntime.Activate(rules, id);
            rules.Drain();
            if (batch.Choice?.Kind == "attack.confirm")
            {
                rules.Resolve("attack");
                rules.Drain();
            }
            if (batch.Choice is { Kind: "surge" })
            {
                rules.Resolve("finish");
                rules.Drain();
            }
            Assert.Null(batch.Choice);
        }

        Begin(caller);
        var id = Assert.Single(Options()).Id;
        board.Map = board.Map with
        {
            Edges = [.. Enumerable.Range(0, 6).Select(x => new EdgeDef($"h:{x},1", "wall", false))]
        };
        Assert.Empty(Options());
        Assert.Throws<OperationError>(() => Use(id));

        board.Map = board.Map with { Edges = [] };
        board.Figures[1] = ally with { X = 0, Y = 2 };
        Assert.Empty(Options());
        Assert.Throws<OperationError>(() => Use(id));
        Assert.Equal(2, board.Activation!.ActionsLeft);
        Assert.Empty(board.Effects.Uses);

        board.Figures[1] = ally;
        Use(id);
        Assert.Equal(1, board.Activation!.ActionsLeft);
        var roll = Assert.Single(board.Rolls);
        Assert.Equal(ally.Id, roll.AttackerFigureId);
        Assert.Equal(enemy.Id, roll.Target?.Id);

        var use = Assert.Single(board.Effects.Uses);
        Assert.Equal(caller.GroupId, use.GroupId);
        board.Effects.Uses[0] = JsonSerializer.Deserialize<EffectUse>(
            JsonSerializer.SerializeToUtf8Bytes(use, Database.Json), Database.Json)!;

        board.Figures[0] = caller with { X = 2, Y = 0 };
        Begin(ally);
        Assert.Empty(Options());
        Assert.Equal(2, board.Activation!.ActionsLeft);

        Begin(otherCaller);
        Use(Assert.Single(Options()).Id);
        Assert.Equal(otherAlly.Id, board.Rolls[^1].AttackerFigureId);
        Assert.Equal(2, board.Effects.Uses.Count);

        board.Round++;
        Begin(ally);
        Use(Assert.Single(Options()).Id);
        Assert.Equal(caller.Id, board.Rolls[^1].AttackerFigureId);
    }

    [Theory]
    [InlineData(false, 1, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 3, false)]
    public async Task ControlledAttackMenuRequiresALegalTarget(
        bool controlAttacker, int defenderX, bool canAttack)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("direct-patrol", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"choose","choiceId":"directed","prompt":"选择巡逻棋子","required":true,
             "source":{"kind":"playerChoice","objectKind":"figure","relation":"enemy","tags":["patrol"]}}
            """,
            $$"""
            {"type":"choose","choiceId":"action","prompt":"选择行动","required":true,"source":[
              {"id":"move","label":"移动"},
              {"id":"attack","label":"攻击","condition":{
                "type":"canAttack","ref":"choice.directed","controlAttacker":{{(controlAttacker ? "true" : "false")}} } }]}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.action","operator":"eq","value":"attack"},
             "then":[{"type":"extraAttack","controlAttacker":true,
                      "attacker":{"kind":"context","selector":"choice.directed"}}]}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var configured = NestedAttackPackage(demo, blueHealth: 20);
        var package = configured with
        {
            Effects = [effect],
            Units = configured.Units.Select(unit => unit.Id == Enemy
                ? unit with { Attack = new("melee", ["strike"]), Tags = ["patrol"] }
                : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var board = room.Board;
        var caller = NoticeFigure("caller", "caller-group", "p1", Unit, 4, 1);
        var patrol = NoticeFigure("patrol", "patrol-group", "p2", Enemy, 1, 1);
        var defender = NoticeFigure("defender", "defender-group", "p2", "p2-unit-2", defenderX, 2);
        board.Figures.AddRange([caller, patrol, defender]);
        board.Groups.AddRange(new[] { caller, patrol, defender }.Select(figure =>
            new GroupView(figure.GroupId, figure.Owner, figure.UnitDefId, "演习小组", false, [figure.Id])));
        board.Map = new("training-ground", "训练场", 5, 4, [".....", ".....", ".....", "....."], [], null);
        board.Activation = new(caller.GroupId, "p1", caller.Id, 2, []);

        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var batch = new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p1", null, hooks, batch);
        var action = Assert.Single(EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)));
        EffectRuntime.Activate(rules, action.Id);
        rules.Drain();
        Assert.Equal(patrol.Id, Assert.Single(batch.Choice!.Options).Id);
        rules.Resolve(patrol.Id);
        rules.Drain();

        Assert.Equal("p1", batch.Choice!.Seat);
        Assert.Equal(canAttack ? ["move", "attack"] : new[] { "move" },
            batch.Choice.Options.Select(option => option.Id).ToArray());
        if (canAttack)
        {
            rules.Resolve("attack");
            rules.Drain();
            Assert.Equal("attack.confirm", batch.Choice?.Kind);
            rules.Resolve("attack");
            rules.Drain();
            var roll = Assert.Single(board.Rolls);
            Assert.Equal(patrol.Id, roll.AttackerFigureId);
            Assert.Equal(defender.Id, roll.Target?.Id);
        }
    }

    [Fact]
    public async Task ControlledAttackUsesTheControllerAndKeepsTheDefenderSeat()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var command = Effect("direct-opponent", "unit", Unit, RuleTiming.EffectActivate, """
            {"type":"extraAttack","controlAttacker":true,
             "attacker":{"kind":"playerChoice","relation":"enemy","objectKind":"figure",
                         "maxFigureCost":{"ref":"threat-level"}}}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var bonus = Effect("precision-training", "unit", Enemy, RuleTiming.AttackRoll, """
            {"type":"modifyRoll","roll":"current","field":"damage","delta":1}
            """) with
        {
            Conditions = new("compare")
            {
                Ref = "source.seat", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("p2")
            }
        };
        var package = NestedAttackPackage(demo, blueHealth: 20);
        package = package with
        {
            Effects = [command, bonus],
            Units = package.Units.Select(unit => unit.Id == Enemy
                ? unit with { Cost = 3, Figures = 1, Attack = new("melee", ["strike"]) } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board;
        var caller = NoticeFigure("caller", "caller-group", "p2", Unit, 0, 1) with { Label = "观察员" };
        var enemy = NoticeFigure("enemy", "enemy-group", "p1", Enemy, 1, 1)
            with { Markers = [new("power.damage", "伤害强化", 1)] };
        var defender = NoticeFigure("defender", "defender-group", "p1", "p2-unit-2", 2, 1)
            with { Label = "巡卫", Markers = [new("power.block", "格挡强化", 1)] };
        board.Figures.AddRange([caller, enemy]);
        board.Groups.AddRange(new[] { caller, enemy, defender }.Select(figure =>
            new GroupView(figure.GroupId, figure.Owner, figure.UnitDefId, "演习小组", false, [figure.Id])));
        board.Map = new("training-ground", "训练场", 3, 3, ["...", "...", "..."], [], null);
        ModePreset.EnsureTrackers(room);
        var levelIndex = board.Trackers.FindIndex(tracker => tracker.Id == "threat-level");
        board.Trackers[levelIndex] = board.Trackers[levelIndex] with { Value = 2 };
        board.Activation = new(caller.GroupId, "p2", caller.Id, 2, []);
        var hooks = new RuleHooks();
        BoardActions.RegisterAttack(hooks);
        var batch = new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p2", null, hooks, batch);
        ActionOptionView[] Options() => EffectRuntime.Options(room, "p2",
            new(board.Phase, "p2", null, null, null, 0, 2, 0, 0, [], null, null)).ToArray();

        Assert.Empty(Options());
        board.Trackers[levelIndex] = board.Trackers[levelIndex] with { Value = 3 };
        var action = Assert.Single(Options());
        board.Figures.Add(defender);
        EffectRuntime.Activate(rules, action.Id);
        rules.Drain();
        // 代为攻击的棋子唯一，宣告攻击仍由控制方选目标。
        Assert.Collection(batch.Choice!.Options,
            option => Assert.Contains("观察员", option.Label),
            option => Assert.Contains("巡卫", option.Label));
        // 普通目标待选按枚举次序编号，选择第二枚棋子。
        Resolve("p2", "attack.target", batch.Choice.Options[1].Id);
        Resolve("p2", "attack.confirm", "attack");
        Resolve("p2", "attack.powerMarker", "power.damage");
        Resolve("p1", "attack.powerMarker", "power.block");

        Assert.Null(batch.Choice);
        Assert.Null(board.Attack);
        Assert.Equal(1, board.Activation!.ActionsLeft);
        Assert.Equal("p1", board.Figures.Single(figure => figure.Id == enemy.Id).Owner);
        var roll = Assert.Single(board.Rolls);
        Assert.Equal(enemy.Id, roll.AttackerFigureId);
        Assert.Equal(defender.Id, roll.Target?.Id);
        Assert.Equal(2, roll.Modifiers.Damage);
        Assert.Equal(1, roll.Modifiers.Block);

        void Resolve(string seat, string kind, string option)
        {
            Assert.Equal(seat, batch.Choice!.Seat);
            Assert.Equal(kind, batch.Choice.Kind);
            rules.Resolve(option);
            rules.Drain();
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public async Task EffectCanChooseAndMoveAnOpposingFigure(int destinationX, int enteredSpaces)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var command = Effect("direct-movement", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"choose","choiceId":"mover","source":{"kind":"playerChoice","relation":"enemy",
             "objectKind":"figure","maxFigureCost":3},"required":true,"prompt":"选择移动棋子"}
            """,
            """
            {"type":"move","target":{"kind":"context","selector":"choice.mover"},"points":1,"mode":"voluntarySpaces","allowStay":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var respond = Effect("report-movement", "unit", Enemy, RuleTiming.FigureEnterSpace,
            """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""");
        var package = demo with
        {
            Effects = [command, respond],
            Units = demo.Units.Select(unit => unit.Id == Enemy
                ? unit with { Cost = 3, Figures = 1 } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var board = room.Board;
        var caller = NoticeFigure("caller", "caller-group", "p1", Unit, 0, 1);
        var enemy = NoticeFigure("enemy", "enemy-group", "p2", Enemy, 1, 1);
        board.Figures.AddRange([caller, enemy]);
        board.Groups.AddRange(new[] { caller, enemy }.Select(figure =>
            new GroupView(figure.GroupId, figure.Owner, figure.UnitDefId, "巡逻小组", false, [figure.Id])));
        board.Map = new("training-ground", "训练场", 3, 3, ["...", "...", "..."], [], null);
        ModePreset.EnsureTrackers(room);
        board.Activation = new(caller.GroupId, "p1", caller.Id, 2, []);
        var batch = new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        var action = Assert.Single(EffectRuntime.Options(room, "p1",
            new(board.Phase, "p1", null, null, null, 0, 2, 0, 0, [], null, null)));

        EffectRuntime.Activate(rules, action.Id);
        rules.Drain();
        Assert.Equal("p1", batch.Choice!.Seat);
        Assert.Equal(enemy.Id, Assert.Single(batch.Choice.Options).Id);
        rules.Resolve(enemy.Id);
        rules.Drain();
        Assert.Equal("p1", batch.Choice!.Seat);
        rules.Resolve($"cell:{destinationX}:1");
        rules.Drain();

        Assert.Null(batch.Choice);
        var moved = board.Figures.Single(figure => figure.Id == enemy.Id);
        Assert.Equal("p2", moved.Owner);
        Assert.Equal((destinationX, 1), (moved.X, moved.Y));
        Assert.Equal(enteredSpaces, board.Trackers.Single(tracker => tracker.Id == "vp-p2").Value);
        Assert.Equal(1, board.Activation!.ActionsLeft);
    }

    [Theory]
    [InlineData("p2", "cell:3:2", false, "v:4,2")]
    [InlineData("p2", "cell:3:2", true, "h:3,3")]
    [InlineData("p2", "cell:2:2", false, null)]
    [InlineData("p2", null, false, null)]
    [InlineData("p1", "cell:3:2", false, null)]
    public async Task PushCanOpenAnUnlockedDoorAtAnOpposingFiguresDestination(string owner, string? destination,
        bool multipleDoors, string? openedDoor)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("push-and-open", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"move","mode":"push","points":1,"optional":true,"allowStay":true,"storeAs":"pushed",
             "target":{"kind":"adjacent","objectKind":"figure"},
             "destination":{"kind":"playerChoice","objectKind":"space"},
             "onMoved":[{"type":"openAdjacentUnlockedDoor","target":{"kind":"context","selector":"pushed","relation":"enemy"}}]}
            """,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var package = demo with { Effects = [effect] };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var board = room.Board;
        var source = NoticeFigure("source", "source-group", "p1", Unit, 1, 2);
        var pushed = NoticeFigure("pushed", "pushed-group", owner, Enemy, 2, 2);
        board.Figures.AddRange([source, pushed]);
        board.Groups.AddRange(new[] { source, pushed }.Select(figure =>
            new GroupView(figure.GroupId, figure.Owner, figure.UnitDefId, "巡逻小组", false, [figure.Id])));
        board.Map = new("training-ground", "训练场", 5, 5, [".....", ".....", ".....", ".....", "....."],
            [
                new("h:2,3", "door", false),
                new("h:3,2", "door", false) { Locked = true },
                new("h:3,3", "door", false) { OpenSeats = multipleDoors ? ["p1"] : ["p2"] },
                new("v:4,2", "door", false)
            ], null);
        DoorObjects.Initialize(board, []);
        ModePreset.EnsureTrackers(room);
        board.Activation = new(source.GroupId, source.Owner, source.Id, 2, []);
        var batch = new RuleBatch(RoomState.NewId());
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "push-and-open", new(source.Owner, source.Id));
        rules.Drain();

        var move = Assert.IsType<PendingChoice>(batch.Choice);
        rules.Resolve(destination ?? move.Options.Single(option => option.Label == "跳过").Id);
        rules.Drain();
        if (multipleDoors)
        {
            var choice = Assert.IsType<PendingChoice>(batch.Choice);
            Assert.Equal("p1", choice.Seat);
            Assert.Equal(new[] { "h:3,3", "v:4,2" }, choice.Options.Select(option => option.Id).Order());
            Assert.Equal(0, board.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
            rules.Resolve(openedDoor!);
            rules.Drain();
        }

        Assert.Equal(destination == "cell:3:2" ? 3 : 2, board.Figures.Single(item => item.Id == pushed.Id).X);
        Assert.All(board.Map.Edges, edge => Assert.Equal(edge.Id == openedDoor, edge.Open));
        Assert.Equal(1, board.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.Null(batch.Choice);
    }

    [Fact]
    public async Task ConsecutiveInsertedAttacksExcludeAllUsedTargetsAndDice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("split-volley", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},
             "attack":{"type":"ranged","dice":[],"diceChoice":{"count":1,"limits":{"strike":1,"aim":1,"practice":1}}},
             "storeAs":"first"}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var second = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"extraAttack","attacker":{"kind":"self"},
             "attack":{"type":"ranged","dice":[],"diceChoice":{"count":1,"limits":{"strike":1,"aim":1,"practice":1}}},
             "excludeTargetRefs":["first.target"],"excludeDiceRefs":["first.chosenDice"],"storeAs":"second"}
            """, Database.Json)!;
        var third = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"if","condition":{"type":"compare","ref":"second.performed","operator":"eq","value":true},
             "then":[{"type":"extraAttack","attacker":{"kind":"self"},
             "attack":{"type":"ranged","dice":[],"diceChoice":{"count":1,"limits":{"strike":1,"aim":1,"practice":1}}},
             "excludeTargetRefs":["first.target","second.target"],
             "excludeDiceRefs":["first.chosenDice","second.chosenDice"],"storeAs":"third"}]}
            """, Database.Json)!;
        var exhausted = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"extraAttack","attacker":{"kind":"self"},
             "attack":{"type":"ranged","dice":[],"diceChoice":{"count":1,"limits":{"strike":1,"aim":1,"practice":1}}},
             "excludeDiceRefs":["first.chosenDice","second.chosenDice","third.chosenDice"]}
            """, Database.Json)!;
        effect = effect with { Operations = [.. effect.Operations, second, third, exhausted] };
        var room = await Create(http, token, [effect], package =>
        {
            var configured = NestedAttackPackage(package, blueHealth: 20);
            return configured with
            {
                Dice = [.. configured.Dice, configured.Dice.Single(die => die.Id == "strike")
                    with { Id = "practice", Name = "练习骰" }]
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var first = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var next = (await Place(red, "p2", 1, 2, token)).FigureIds[0];
        var last = (await Place(red, "p2", 0, 1, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var option = Assert.Single(table.Action.Available, item => item.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        Assert.Equal("attack.target", table.Action.Choice!.Kind);
        var firstTarget = Assert.Single(table.Action.Choice.Options!, item => item.Label.EndsWith("（第 2 行第 3 列）"));
        table = await red.Apply(Choose(table, firstTarget.Id), token);
        Assert.Equal("attack.dice", table.Action.Choice!.Kind);
        table = await red.Apply(Choose(table, "strike"), token);

        Assert.Equal("attack.target", table.Action.Choice!.Kind);
        var remainingTargets = table.Action.Choice.Options!;
        Assert.Equal(2, remainingTargets.Length);
        var nextTarget = Assert.Single(remainingTargets, item => item.Label.EndsWith("（第 3 行第 2 列）"));
        Assert.Single(remainingTargets, item => item.Label.EndsWith("（第 2 行第 1 列）"));
        table = await red.Apply(Choose(table, nextTarget.Id), token);
        Assert.Equal("attack.dice", table.Action.Choice!.Kind);
        Assert.Equal(new[] { "aim", "practice" }.Order(), table.Action.Choice.Options!.Select(item => item.Id).Order());
        table = await red.Apply(Choose(table, "aim"), token);

        Assert.Null(table.Action.Choice);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.Equal(new[] { first, next, last }, table.Rolls.Select(roll => roll.Target!.Id));
        Assert.Equal(new[] { "strike", "aim", "practice" },
            table.Rolls.Select(roll => Assert.Single(roll.Dice, die => die.Pool == "attack").DieId));
    }

    [Fact]
    public async Task ConsecutiveExtraAttacksUseTheStoredCellAfterTheFirstTargetIsDefeated()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ability = Effect("linked-attacks", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"storeAs":"first",
             "attack":{"type":"melee","dice":["strike"]},
             "target":{"kind":"range","objectKind":"figure","relation":"enemy","range":0,"anchor":"cell:2:1"}}
            """);
        var followUp = JsonSerializer.Deserialize<EffectOp>(
            """
            {"type":"extraAttack","attacker":{"kind":"self"},
             "target":{"kind":"range","objectKind":"figure","relation":"enemy","range":3,"anchor":"first.targetCell"},
             "attackModifiers":{"defenseDice":["guard"]}}
            """, Database.Json)!;
        ability = ability with
        {
            Mode = "activated",
            Cost = new("action", 1) { CountsAsAttack = true },
            Operations = [.. ability.Operations, followUp]
        };
        var room = await Create(http, token, [ability], package => NestedAttackPackage(package, blueHealth: 2));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var firstTarget = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var secondTarget = (await Place(red, "p2", 1, 2, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var option = Assert.Single(table.Action.Available, item => item.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var selected = choice.Options!.FirstOrDefault(item => item.Id == "finish") ?? choice.Options![0];
            table = await red.Apply(Choose(table, selected.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(1, table.Action.ActionsLeft);
        Assert.True(table.Figures.Single(item => item.Id == firstTarget).Defeated);
        Assert.Collection(table.Rolls,
            first =>
            {
                Assert.Equal(firstTarget, first.Target?.Id);
                Assert.Equal(new Cell(2, 1), first.TargetCell);
            },
            second =>
            {
                Assert.Equal(secondTarget, second.Target?.Id);
                Assert.Contains(second.Dice, die => die.Pool == "defense" && die.DieId == "guard");
            });
    }

    [Fact]
    public async Task ExtraAttackCanUseThePreviousTargetCellAndAddDefenseDice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("follow-up", "unit", Unit, RuleTiming.AttackAfter,
            """{"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"enemy","objectKind":"figure","range":3,"anchor":"attack.targetCell"},"attackModifiers":{"defenseDice":["guard"]}}""")
            with { Limits = new(PerActivation: 1) };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        var originalTarget = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var nearGroup = await red.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        var nearId = nearGroup.Groups[^1].FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId = nearId, x = 0, y = 2 }, token);
        var farGroup = await red.Apply(new { type = "group.create", unitDefId = "p2-unit-3", owner = "p2" }, token);
        var farId = farGroup.Groups[^1].FigureIds[0];
        var positioned = await red.Apply(new { type = "figure.move", figureId = farId, x = 0, y = 5 }, token);
        Assert.Equal((0, 2), (positioned.Figures.Single(figure => figure.Id == nearId).X,
            positioned.Figures.Single(figure => figure.Id == nearId).Y));
        Assert.Equal((0, 5), (positioned.Figures.Single(figure => figure.Id == farId).X,
            positioned.Figures.Single(figure => figure.Id == farId).Y));
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        red.ConfirmAttacks = false;
        var table = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = redId,
            target = new { kind = "figure", id = originalTarget }
        }, token);

        for (var step = 0; table.Action.Choice is { } choice && choice.Kind != "attack.confirm" && !choice.Options!.Any(option => option.Id == nearId) && step < 12; step++)
        {
            var options = choice.Options!;
            var option = options.FirstOrDefault(item => item.Id == "finish") ?? options[0];
            table = await red.Apply(Choose(table, option.Id), token);
        }

        if (table.Action.Choice is { Kind: not "attack.confirm" } targetChoice)
        {
            var options = targetChoice.Options!;
            Assert.Contains(options, option => option.Id == nearId);
            Assert.DoesNotContain(options, option => option.Id == farId);
            table = await red.Apply(Choose(table, nearId), token);
        }
        Assert.Equal("attack.confirm", table.Action.Choice?.Kind);
        Assert.Single(table.Rolls);
        var preview = await red.Invoke<AttackPreview>("QueryAttackPreview", [table.Action.Choice!.Attack!], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Contains(preview.DefenseDice, d => d.DieId == "guard");
        for (var step = 0; table.Action.Choice is { } choice && step < 12; step++)
        {
            var options = choice.Options!;
            var option = options.FirstOrDefault(item => item.Id == "finish") ?? options[0];
            table = await red.Apply(Choose(table, option.Id), token);
        }

        Assert.Null(table.Action.Choice);
        Assert.Equal(2, table.Rolls.Count);
        var followUp = Assert.Single(table.Rolls, roll => roll.Target?.Id == nearId);
        Assert.Contains(followUp.Dice, die => die.Pool == "defense" && die.DieId == "guard");

        static object Choose(TableView current, string optionId) => new
        {
            type = "choice.resolve", choiceId = current.Action.Choice!.Id, optionId,
            seq = current.Seq, requestId = Guid.NewGuid()
        };
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    public async Task InsertedAttackModifiersOnlyAffectTheirOwnAttack(bool buySurge, int blastDamage)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var insert = Effect("inserted-attack", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackModifiers":{"accuracy":2,"damage":1,"blast":2,"attackDice":["aim"],"surges":[{"cost":1,"damage":5,"blast":1,"textZh":"临时电"}]}}""");
        var room = await Create(http, token, [insert], package =>
        {
            var configured = NestedAttackPackage(package, blueHealth: 20);
            return configured with
            {
                Dice = configured.Dice.Select(die => die.Id == "aim"
                    ? die with { Faces = die.Faces.Select(face => face with { Surge = 1 }).ToArray() } : die).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redId = redGroup.FigureIds[0];
        var blueId = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var adjacentId = (await Place(red, "p2", 2, 0, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        Assert.Equal("action.inserted", table.Action.Choice?.Kind);
        table = await red.Apply(Choose(table, "attack"), token);
        Assert.Equal("attack.target", table.Action.Choice?.Kind);
        var targetOption = Assert.Single(table.Action.Choice!.Options!, option => option.Label.EndsWith("（第 2 行第 3 列）"));
        Assert.Equal(blueId, targetOption.Target?.Id);
        red.ConfirmAttacks = false;
        var other = Assert.Single(table.Action.Choice.Options!, o => o.Target?.Id == adjacentId);
        table = await red.Apply(Choose(table, other.Id), token);
        Assert.Equal("attack.confirm", table.Action.Choice?.Kind);
        Assert.Empty(table.Rolls);
        Assert.Equal(2, table.Action.ActionsLeft);
        table = await red.Apply(Choose(table, "back"), token);
        Assert.Equal("attack.target", table.Action.Choice?.Kind);
        table = await red.Apply(Choose(table, targetOption.Id), token);
        var request = table.Action.Choice!.Attack!;
        Assert.Equal(blueId, request.Target!.Id);
        var preview = await red.Invoke<AttackPreview>("QueryAttackPreview", [request], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.Equal(3, preview.AttackDice.Length);
        Assert.Contains(preview.Modifiers, m => m.Field == "accuracy" && m.Amount == 2);
        Assert.Contains(preview.Surges, s => s.Label.Contains("临时电"));
        table = await red.Apply(Choose(table, "attack"), token);
        Assert.Equal("surge", table.Action.Choice?.Kind);
        var options = table.Action.Choice!.Options!;
        Assert.Contains(options, option => option.Id == "0");
        var addedSurge = Assert.Single(options, option => option.Label.Contains("临时电"));
        if (buySurge)
            table = await red.Apply(Choose(table, addedSurge.Id), token);
        table = await red.Apply(Choose(table, "finish"), token);

        Assert.Null(table.Action.Choice);
        var insertedRoll = Assert.Single(table.Rolls);
        Assert.Equal(blueId, insertedRoll.Target?.Id);
        Assert.Equal(2, insertedRoll.Modifiers.Accuracy);
        Assert.Equal(1, insertedRoll.Modifiers.Damage);
        Assert.Equal(buySurge ? 12 : 7, insertedRoll.Tally!.Damage);
        Assert.Equal(blastDamage, table.Figures.Single(figure => figure.Id == adjacentId).Damage);
        Assert.Equal(["strike", "aim", "aim"], insertedRoll.Dice.Where(die => die.Pool == "attack")
            .Select(die => die.DieId));

        table = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = redId, target = new { kind = "figure", id = blueId }
        }, token);
        Assert.Equal("surge", table.Action.Choice?.Kind);
        Assert.DoesNotContain(table.Action.Choice!.Options!, option => option.Label.Contains("临时电"));
        table = await red.Apply(Choose(table, "finish"), token);

        Assert.Equal(2, table.Rolls.Count);
        var ordinaryRoll = table.Rolls[^1];
        Assert.Equal(blastDamage, table.Figures.Single(figure => figure.Id == adjacentId).Damage);
        Assert.Equal(0, ordinaryRoll.Modifiers.Accuracy);
        Assert.Equal(0, ordinaryRoll.Modifiers.Damage);
        Assert.Equal(["strike", "aim"], ordinaryRoll.Dice.Where(die => die.Pool == "attack")
            .Select(die => die.DieId));
    }

    [Fact]
    public async Task SuppressedInsertedAttackSkipsAttackWindowEffects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var response = Effect("attack-response", "unit", Unit, RuleTiming.AttackDeclare,
            """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""");
        var insert = Effect("inserted-attack", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackModifiers":{"suppressAbilities":true}}""");
        var room = await Create(http, token, [response, insert], package => NestedAttackPackage(package));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var target = (await Place(red, "p2", 2, 1, token)).FigureIds[0];

        var table = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        table = await red.Apply(Choose(table, "attack"), token);
        if (table.Action.Choice?.Kind == "attack.target")
            table = await red.Apply(Choose(table, target), token);
        if (table.Action.Choice?.Kind == "surge")
            table = await red.Apply(Choose(table, "finish"), token);

        var inserted = Assert.Single(table.Rolls);
        Assert.Equal(0, inserted.Modifiers.Block);

        table = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = target }
        }, token);
        if (table.Action.Choice?.Kind == "surge")
            table = await red.Apply(Choose(table, "finish"), token);

        Assert.Equal(2, table.Rolls.Count);
        var ordinary = table.Rolls[^1];
        Assert.Equal(attacker.FigureIds[0], ordinary.AttackerFigureId);
        Assert.Equal(1, ordinary.Modifiers.Block);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuppressedAttackPrecheckDoesNotBorrowReachExtension(bool extraAttack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reach = Effect("reach-extension", "unit", Unit, RuleTiming.AttackTargeting,
            """{"type":"modifyAttack","options":[{"id":"reach","label":"延伸攻击","reach":3}]}""")
            with { Mode = "activated" };
        var attack = extraAttack
            ? Effect("suppressed-extra-attack", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"extraAttack","attacker":{"kind":"self"},"requireCandidate":true,"attackModifiers":{"suppressAbilities":true}}""")
            : Effect("suppressed-inserted-attack", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackModifiers":{"suppressAbilities":true}}""");
        var room = await Create(http, token, [reach, attack], package =>
        {
            var configured = NestedAttackPackage(package);
            return configured with
            {
                Units = configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Attack = new AttackDef("melee", ["strike"]) { Reach = 1 } }
                    : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        await Place(red, "p2", 4, 1, token);

        var started = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        Assert.NotEqual("action.inserted", started.Action.Choice?.Kind);
        Assert.DoesNotContain(started.Rolls, roll => roll.AttackerFigureId == attacker.FigureIds[0]);
    }

    [Fact]
    public async Task SuppressedInsertedAttackCanStillUseAnAdjacentTarget()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reach = Effect("reach-extension", "unit", Unit, RuleTiming.AttackTargeting,
            """{"type":"modifyAttack","options":[{"id":"reach","label":"延伸攻击","reach":3}]}""")
            with { Mode = "activated" };
        var insert = Effect("suppressed-inserted-attack", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackModifiers":{"suppressAbilities":true}}""");
        var room = await Create(http, token, [reach, insert], package =>
        {
            var configured = NestedAttackPackage(package);
            return configured with
            {
                Units = configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Attack = new AttackDef("melee", ["strike"]) { Reach = 1 } }
                    : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        await Place(red, "p2", 2, 1, token);

        var started = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        Assert.Equal("action.inserted", started.Action.Choice?.Kind);
        Assert.Contains(started.Action.Choice!.Options!, option => option.Id == "attack");

        var attacked = await red.Apply(Choose(started, "attack"), token);
        while (attacked.Action.Choice?.Kind == "surge")
            attacked = await red.Apply(Choose(attacked, "finish"), token);
        Assert.Contains(attacked.Rolls, roll => roll.AttackerFigureId == attacker.FigureIds[0]);
    }

    private static PackageDef NestedAttackPackage(PackageDef package, int redHealth = 8, int blueHealth = 8) => package with
    {
        Dice = package.Dice.Select(die => die with
        {
            Faces = Enumerable.Repeat(die.Pool == "defense"
                ? new DieFace(0, 0, 0, 0, 0, 0, null)
                : new DieFace(2, 0, 6, 0, 0, 0, null), 6).ToArray()
        }).ToArray(),
        Units = package.Units.Select(unit => unit.Id switch
        {
            Unit => unit with { Health = redHealth },
            Enemy => unit with { Health = blueHealth },
            _ => unit
        }).ToArray()
    };

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("firstDefeat")]
    [InlineData("secondDefeat")]
    [InlineData("otherAbility")]
    [InlineData("noExport")]
    public async Task CompletedAbilityCommandUsesOriginalActorAndSurvivingTarget(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var ability = Effect("sequence", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"attack":{"type":"melee","dice":["strike"]},"storeAs":"first"}
            """,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"attack":{"type":"melee","dice":["strike"]},
             "target":{"kind":"context","selector":"first.target"}}
            """) with
        {
            Mode = "activated", Cost = new("action", 1) { CountsAsAttack = true },
            Completion = mode == "noExport" ? null : new("first.target")
        };
        var follow = Effect("follow", "card", card, RuleTiming.EffectAfter,
            """
            {"type":"extraAttack","attacker":{"kind":"self"},"requireCandidate":true,
             "target":{"kind":"context","selector":"effect.target"}}
            """,
            """{"type":"applyCondition","conditionId":"alert","target":{"kind":"self"}}""") with
        {
            Source = new("card", card) { CommandResponse = "effectUser" },
            Conditions = new("compare") { Ref = "effect.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(mode == "otherAbility" ? "other" : ability.Id) }
        };
        var room = await Create(http, token, [ability, follow], demo =>
            NestedAttackPackage(demo, blueHealth: mode switch { "firstDefeat" => 2, "secondDefeat" => 4, _ => 20 }) with
            {
                Conditions = [.. demo.Conditions, new("alert", "警戒", "#8866aa")],
                Cards = demo.Cards.Select(c => c.Id == card
                    ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray()
            });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        await Place(red, "p2", 1, 2, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var action = Assert.Single(view.Action.Available, a => a.Type == "effect.activate");
        view = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        Assert.Equal("attack.target", view.Action.Choice!.Kind);
        view = await red.Apply(Choose(view, view.Action.Choice.Options![0].Id), token);
        var asked = 0;
        for (var step = 0; view.Action.Choice is { } prompt && step < 15; step++)
        {
            Assert.NotEqual("attack.target", prompt.Kind);
            if (prompt.Options!.Any(o => o.Id == "play"))
            {
                Assert.Equal(2, view.Rolls.Count);
                asked++;
                view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
            }
            else
                view = await red.Apply(Choose(view, prompt.Options!.FirstOrDefault(o => o.Id == "finish")?.Id
                    ?? prompt.Options![0].Id), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode is "play" or "skip" ? 1 : 0, asked);
        Assert.Equal(mode switch { "play" => 3, "firstDefeat" => 1, _ => 2 }, view.Rolls.Count);
        Assert.All(view.Rolls, r => Assert.Equal(target, r.Target?.Id));
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.Equal(mode == "play", view.Figures.Single(f => f.Id == actor.FigureIds[0]).Conditions.Contains("alert"));
        Assert.Equal(mode == "play", view.Zones.Single(z => z.Id == "p1-discard").Cards.Any(c => c.DefId == card));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(2, undo.Action.ActionsLeft);
        Assert.Contains(undo.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.DefId == card);
        Assert.DoesNotContain("alert", undo.Figures.Single(f => f.Id == actor.FigureIds[0]).Conditions);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    public async Task CommandActionOptionsUseActualPaymentAndUndo(int available, int paid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var effect = Effect("select", "card", card, RuleTiming.CommandCardPlay,
            """
            {"type":"if","condition":{"type":"compare","ref":"cost.actions","operator":"eq","value":2},
             "then":[{"type":"extraMovement","points":{"ref":"source.speed"},"target":{"kind":"self"}},
                     {"type":"applyCondition","target":{"kind":"self"},"conditionId":"ready","duration":{"type":"round"}}],
             "else":[{"type":"applyCondition","target":{"kind":"self"},"conditionId":"alert","duration":{"type":"round"}}]}
            """) with { Cost = new("action", 1) { ActionOptions = ["警戒", "准备"] } };
        var room = await Create(http, token, [effect], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("alert", "警戒", "#8866aa"), new("ready", "准备", "#664466")],
            Units = demo.Units.Select(u => u with { Speed = 4 }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card ? c with { Cost = 0,
                    CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } }
                : c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        if (paid == 0 && available > 0)
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var hand = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var cardId = Assert.Single(hand.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        var before = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        for (var i = 2; i > available; i--)
            before = await red.Apply(new { type = "action.move" }, token);
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } };
        if (available == 0)
        {
            Assert.Contains("行动", (await red.Do(play, token)).Error);
            return;
        }
        var view = await red.Apply(play, token);
        if (paid == 0)
        {
            var ask = await blue.View(v => v.Seq == view.Seq, token);
            var cancel = await blue.Apply(Choose(ask, ask.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
            view = await red.View(v => v.Seq == cancel.Seq, token);
        }
        else if (available == 2)
        {
            Assert.Equal(available, view.Action.ActionsLeft);
            Assert.Equal(["1", "2"], view.Action.Choice!.Options!.Select(o => o.Id));
            view = await red.Apply(Choose(view, paid.ToString()), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(available - paid, view.Action.ActionsLeft);
        Assert.Equal(before.Action.MovementPoints + (paid == 2 ? 4 : 0), view.Action.MovementPoints);
        var conditions = view.Figures.Single(f => f.Id == figureId).Conditions;
        Assert.Equal(paid == 1, conditions.Contains("alert"));
        Assert.Equal(paid == 2, conditions.Contains("ready"));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(available, undo.Action.ActionsLeft);
        Assert.Equal(before.Action.MovementPoints, undo.Action.MovementPoints);
        Assert.Equal(cardId, Assert.Single(undo.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
        Assert.Empty(undo.Figures.Single(f => f.Id == figureId).Conditions);
    }

    [Theory]
    [InlineData("draw", 2)]
    [InlineData("skip", 0)]
    [InlineData("other", 1)]
    [InlineData("empty", 1)]
    [InlineData("borrow", 2)]
    [InlineData("blocked", 1)]
    [InlineData("noDeck", 0)]
    public async Task RemoveOpponentCommandDiscardPreservesOtherZonesAndUndoes(string mode, int prevented)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string source = "p1-card-01", borrow = "p1-card-02";
        var effects = new List<EffectDef>
        {
            Effect("clear", "card", source, RuleTiming.CommandCardPlay,
                """{"type":"strain","amount":2,"target":{"kind":"self"}}""",
                """{"type":"removeOpponentCommandDiscard"}""",
                """
                {"type":"if","condition":{"type":"tag","ref":"source.figure","tag":"scout"},
                 "then":[{"type":"drawCommands","count":1}]}
                """),
            Effect("borrow", "card", borrow, RuleTiming.CommandCardPlay, """{"type":"borrowCommand"}""")
                with { Cost = new("action", 1) }
        };
        if (mode == "blocked")
            effects.Add(Effect("block", "unit", Unit, RuleTiming.ActivationStart, """{"type":"preventCommandDraw"}"""));
        var room = await Create(http, token, effects.ToArray(), demo => demo with
        {
            Units = demo.Units.Select(u => u with { Health = 8, Tags = mode == "other" ? [] : ["scout"] }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id is source or borrow
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        static ZoneView Zone(TableView v, string id) => v.Zones.Single(z => z.Id == id);
        object Play(string cardId) => new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } };
        if (mode != "empty")
            await blue.Apply(new { type = "card.add", zoneId = "p2-discard", defId = "p2-card-02" }, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-01" }, token);
        await blue.Apply(new { type = "card.add", zoneId = "p2-deck", defId = "p2-card-03" }, token);
        if (mode != "noDeck")
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-03", count = 3 }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode == "borrow")
        {
            var hand = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = borrow }, token);
            var loan = await red.Apply(Play(Zone(hand, "p1-hand").Cards.Single().Id), token);
            Assert.Single(Zone(loan, "p1-hand").BorrowedCommandIds!);
        }
        if (mode != "empty")
            await blue.Apply(new { type = "card.add", zoneId = "p2-discard", defId = "p2-card-03" }, token);
        var before = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = source }, token);
        var ids = Zone(before, "p2-discard").Cards.Select(c => c.Id).ToArray();
        var cardId = Zone(before, "p1-hand").Cards.Single().Id;
        var view = await red.Apply(Play(cardId), token);
        if (mode != "noDeck")
        {
            Assert.Equal(ids, Zone(view, "p2-discard").Cards.Select(c => c.Id));
            Assert.Null((await blue.View(v => v.Seq == view.Seq, token)).Action.Choice!.Options);
            view = await red.Apply(Choose(view, prevented == 0 ? "@skip" : prevented.ToString()), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Empty(Zone(view, "p2-discard").Cards);
        Assert.Null(Zone(view, "p1-hand").BorrowedCommandIds);
        Assert.Single(Zone(view, "p2-deck").Cards);
        Assert.Single(Zone(view, "p2-hand").Cards);
        var drawn = mode is "other" or "blocked" or "noDeck" ? 0 : 1;
        Assert.Equal(drawn, Zone(view, "p1-hand").Cards.Length);
        Assert.Equal(Zone(before, "p1-deck").Cards.Length - prevented - drawn, Zone(view, "p1-deck").Cards.Length);
        Assert.Equal(Zone(before, "p1-discard").Cards.Length + prevented + 1, Zone(view, "p1-discard").Cards.Length);
        Assert.Equal(2 - prevented, view.Figures.Single(f => f.Id == figureId).Damage);
        Assert.Equal(before.Action.ActionsLeft, view.Action.ActionsLeft);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(ids, Zone(undo, "p2-discard").Cards.Select(c => c.Id));
        Assert.Equal(cardId, Zone(undo, "p1-hand").Cards.Single().Id);
        Assert.Equal(Zone(before, "p1-deck").Cards.Length, Zone(undo, "p1-deck").Cards.Length);
        Assert.Equal(0, undo.Figures.Single(f => f.Id == figureId).Damage);
        if (mode == "borrow")
            Assert.Equal(ids[0], Assert.Single(Zone(undo, "p1-hand").BorrowedCommandIds!));
    }

    [Theory]
    [InlineData("cross")]
    [InlineData("skip")]
    [InlineData("response")]
    [InlineData("wall")]
    [InlineData("door")]
    public async Task MobileTransitIsLimitedToOneCommandRoute(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01", response = "p2-card-01";
        var move = Effect("advance", "card", card, RuleTiming.CommandCardPlay,
            """
            {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces","points":5,"mobileTransit":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """) with { Cost = new("action", 1) };
        var barrier = mode is "wall" or "door";
        var room = await Create(http, token, [move, ExitResponse(response)], demo =>
        {
            var map = demo.Maps[0];
            var terrain = Enumerable.Repeat(new string('x', map.Width), map.Height).ToArray();
            terrain[1] = "..#x.~.." + terrain[1][8..];
            var edges = new List<EdgeDef> { new("v:2,1", "blocking", false), new("v:3,1", "impassable", false) };
            if (barrier)
                edges.AddRange(Enumerable.Range(0, map.Height).Select(y => new EdgeDef($"v:5,{y}", mode, false)));
            return demo with
            {
                Maps = [map with { Terrain = terrain, Edges = [.. edges] }, .. demo.Maps.Skip(1)],
                Conditions = [.. demo.Conditions, new("stun", "眩晕", "#8866aa")],
                Cards = demo.Cards.Select(c => c.Id is card or response ? c with
                    { CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = c.Id == card } } : c).ToArray(),
                Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1,
                    Attack = u.Attack with { Type = "melee" } }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var actor = group.FigureIds[0];
        await Place(blue, "p2", 0, 1, token);
        if (mode == "response")
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = response }, token);
        var hand = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var view = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor } } }, token);
        string[] expected = barrier ? ["cell:4:1", "@skip"] : ["cell:4:1", "cell:5:1", "cell:6:1", "@skip"];
        Assert.Equal(expected.Order(), view.Action.Choice!.Options!.Select(o => o.Id).Order());
        var end = mode == "skip" ? 1 : barrier ? 4 : 6;
        view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : $"cell:{end}:1"), token);
        if (mode == "response")
        {
            // 同一批次从选终点切换到离格响应时，版本号还没有改变。
            Assert.Null(view.Action.Choice!.Options);
            var ask = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
            Assert.Equal(1, ask.Figures.Single(f => f.Id == actor).X);
            var resumed = await blue.Apply(Choose(ask, "@skip"), token);
            view = await red.View(v => v.Seq == resumed.Seq, token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(end, view.Figures.Single(f => f.Id == actor).X);
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.Equal(0, view.Action.MovementPoints);
        var reach = await red.Invoke<ReachView>("QueryReach", [actor, 5], token);
        Assert.DoesNotContain(reach.Cells, c => c.Y != 1 || c.X is 2 or 3);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undo.Figures.Single(f => f.Id == actor).X);
        Assert.Equal(2, undo.Action.ActionsLeft);
        Assert.Contains(undo.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.Id == cardId);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("skip")]
    [InlineData("pass")]
    [InlineData("last")]
    [InlineData("attackLimit")]
    [InlineData("command")]
    [InlineData("free")]
    [InlineData("discard")]
    [InlineData("scenario")]
    [InlineData("restricted")]
    [InlineData("interact")]
    public async Task AfterSpecialRespondsOnceAndWaitsForAdditionalAction(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        const string other = "p1-card-02";
        const string bonus = """{"type":"extraMovement","target":{"kind":"self"},"points":1}""";
        var ability = Effect("advance", "unit", Unit, RuleTiming.EffectActivate, bonus) with
        {
            Mode = "activated", Cost = mode == "free" ? null : new("action", 1) { CountsAsAttack = mode == "attackLimit" },
            Completion = new(null)
        };
        if (mode is "scenario" or "restricted" or "interact")
            ability = ability with
            {
                Source = new("scenario", "supplies") { ActivationActor = true },
                Completion = null, SpecialAction = mode != "interact"
            };
        var command = Effect("order", "card", other, RuleTiming.CommandCardPlay, bonus)
            with { Cost = new("action", 2) };
        var response = Effect("follow", "card", card, RuleTiming.SpecialAfter,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"additional"}""",
            """{"type":"waitForInsertedActions"}""",
            """{"type":"applyCondition","conditionId":"stunned","target":{"kind":"self"}}""")
            with { Source = new("card", card) { CommandResponse = "afterSpecial" } };
        var room = await Create(http, token, [ability, command, response], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("stunned", "眩晕", "#8866aa"),
                new("limited", "限制", "#334455") { PreventSpecialActions = true }],
            Cards = demo.Cards.Select(c => c.Id is card or other ? c with
            {
                Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true }
            } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        if (mode is "restricted" or "interact")
            await red.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "limited" } }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode == "restricted")
        {
            Assert.DoesNotContain(view.Action.Available, a => a.Type == "effect.activate");
            return;
        }
        if (mode == "last")
        {
            view = await red.Apply(new { type = "action.move" }, token);
            Assert.Null(view.Action.Choice);
        }
        if (mode == "command")
        {
            view = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = other }, token);
            var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == other).Id;
            view = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } }, token);
        }
        else if (mode == "discard")
        {
            await red.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "stunned" } }, token);
            view = await red.Apply(new { type = "figure.conditionDiscard", figureId, conditionId = "stunned" }, token);
        }
        else
        {
            var action = Assert.Single(view.Action.Available, a => a.Type == "effect.activate");
            view = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        }
        if (mode is "free" or "interact")
        {
            Assert.Null(view.Action.Choice);
            Assert.Equal(mode == "free" ? 2 : 1, view.Action.ActionsLeft);
            return;
        }
        var left = mode is "last" or "command" ? 0 : 1;
        Assert.Equal(left, view.Action.ActionsLeft);
        view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
        Assert.DoesNotContain("stunned", view.Figures.Single(f => f.Id == figureId).Conditions);
        if (mode != "skip")
        {
            Assert.Equal("action.inserted", view.Action.Choice?.Kind);
            var options = view.Action.Choice!.Options!;
            Assert.Equal(mode != "attackLimit", options.Any(o => o.Id == "attack"));
            if (mode is not ("command" or "discard"))
                Assert.DoesNotContain(options, o => o.Id.StartsWith("effect:"));
            view = await red.Apply(Choose(view, mode == "pass" ? "pass" : "cell:1:2"), token);
            var figure = view.Figures.Single(f => f.Id == figureId);
            Assert.Equal(mode == "pass" ? 1 : 2, figure.Y);
            Assert.Contains("stunned", figure.Conditions);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(left, view.Action.ActionsLeft);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undone.Figures.Single(f => f.Id == figureId).Y);
        Assert.Contains(undone.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.DefId == card);
    }

    // 能力没写“限自己激活时”，也只在自己激活时列出。
    [Fact]
    public async Task UnitAbilitiesAreListedOnlyForTheActingFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("flame", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"damage","target":{"kind":"self"},"amount":1}""") with { Mode = "activated", Cost = new("action", 1) };
        var room = await Create(http, token, [effect]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var groups = new[] { await Place(red, "p1", 1, 1, token), await Place(red, "p1", 3, 1, token) };
        foreach (var group in groups)
        {
            var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
            var option = Assert.Single(view.Action.Available, o => o.Type == "effect.activate");
            Assert.Contains(group.FigureIds[0], option.Id);
            view = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
            Assert.Equal(1, view.Figures.Single(f => f.Id == group.FigureIds[0]).Damage);
            await red.Apply(new { type = "activation.end" }, token);
        }
    }

    [Fact]
    public async Task InsertedAttackCanConsumeAnAttackAction()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("special", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","countsAsAction":true}""")
        ]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        await Place(player, "p2", 2, 1, token);

        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal("action.inserted", started.Action.Choice!.Kind);
        player.ConfirmAttacks = false;
        var confirm = await player.Apply(Choose(started, "attack"), token);
        Assert.Equal("attack.confirm", confirm.Action.Choice?.Kind);
        Assert.Equal(group.FigureIds[0], confirm.Action.Choice!.Attack?.AttackerFigureId);
        Assert.Equal("attack", Assert.Single(confirm.Action.Choice.Options!).Id);
        Assert.Equal(2, confirm.Action.ActionsLeft);
        Assert.Empty(confirm.Rolls);
        await using var restarted = new TactableApp(app.DataPath);
        await using var restored = new TableSession(restarted, player.PlayerId);
        var resumed = await restored.Connect(room, "红方", token);
        Assert.Equal(confirm.Action.Choice.Id, resumed.Action.Choice?.Id);
        Assert.Equal(confirm.Action.Choice.Attack, resumed.Action.Choice!.Attack);
        var after = await restored.Apply(Choose(resumed, "attack"), token);
        Assert.Equal(1, after.Action.ActionsLeft);
        Assert.Contains(after.Rolls, roll => roll.AttackerFigureId == group.FigureIds[0]);
    }

    // 计为攻击行动的特殊行动，在攻击次数或行动用完、没有目标时都不该列出。
    [Theory]
    [InlineData("ready", true)]
    [InlineData("attacked", false)]
    [InlineData("noTarget", false)]
    public async Task SpecialAttackIsOfferedOnlyWhileItCanStart(string mode, bool offered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("charged", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","countsAsAction":true}""") with
            { Mode = "activated" };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package, blueHealth: 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var attacker = group.FigureIds[0];
        var defender = mode == "noTarget" ? null : (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (mode == "attacked")
            table = await red.Apply(new
            {
                type = "attack.roll", attackerFigureId = attacker,
                targetFigureId = defender,
                attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
            }, token);

        Assert.Equal(offered, table.Action.Available.Any(option => option.Type == "effect.activate"));
        if (!offered)
            return;
        var id = table.Action.Available.Single(option => option.Type == "effect.activate").Id;
        table = await red.Apply(new { type = "effect.activate", effectId = id }, token);
        Assert.Equal("action.inserted", table.Action.Choice?.Kind);
        table = await red.Apply(Choose(table, "attack"), token);
        while (table.Action.Choice is { } choice)
            table = await red.Apply(Choose(table, (choice.Options!.FirstOrDefault(o => o.Id == "finish") ?? choice.Options![0]).Id), token);
        Assert.Equal(1, table.Action.ActionsLeft);
        // 打过一次就不再列出，撤销回去又能用。
        Assert.DoesNotContain(table.Action.Available, option => option.Type == "effect.activate");
        table = await red.Apply(new { type = "undo" }, token);
        while (table.Action.ActionsLeft < 2 || table.Action.Choice is not null)
            table = await red.Apply(new { type = "undo" }, token);
        Assert.Contains(table.Action.Available, option => option.Type == "effect.activate");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task PaidMoveOffersAnAttackOnlyWhileTheActivationHasAttackCapacity(bool attackedFirst, bool acceptAttack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("advance", "unit", Unit, RuleTiming.EffectActivate,
            """
            {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces","resolveMovementHooks":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """,
            """
            {"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","countsAsAttack":true}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package, blueHealth: 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var attacker = group.FigureIds[0];
        var defender = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var table = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (attackedFirst)
            table = await red.Apply(new
            {
                type = "attack.roll", attackerFigureId = attacker, targetFigureId = defender,
                attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
            }, token);

        var option = Assert.Single(table.Action.Available, option => option.Type == "effect.activate");
        table = await red.Apply(new { type = "effect.activate", effectId = option.Id }, token);
        table = await red.Apply(Choose(table, "cell:2:2"), token);
        var moved = Assert.Single(table.Figures, figure => figure.Id == attacker);
        Assert.Equal((2, 2), (moved.X, moved.Y));
        if (!attackedFirst)
        {
            Assert.Equal("action.inserted", table.Action.Choice?.Kind);
            table = await red.Apply(Choose(table, acceptAttack ? "attack" : "pass"), token);
            while (table.Action.Choice is { } choice)
            {
                var response = choice.Options!.FirstOrDefault(candidate => candidate.Id == "finish") ?? choice.Options![0];
                table = await red.Apply(Choose(table, response.Id), token);
            }
            Assert.Equal(1, table.Action.ActionsLeft);
            Assert.Equal(!acceptAttack, Assert.Single(table.Action.Available, item => item.Type == "attack").Enabled);
        }
        else
        {
            Assert.Null(table.Action.Choice);
            Assert.Equal(0, table.Action.ActionsLeft);
        }
        Assert.Equal(attackedFirst || acceptAttack ? 1 : 0, table.Rolls.Count(roll => roll.AttackerFigureId == attacker));
    }

    [Fact]
    public async Task AdditionalAttackPermissionReadsCurrentDamage()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("assault", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"allowMultipleAttacks","target":{"kind":"self"},"minDamage":1}""");
        var room = await Create(http, token, [effect], package => NestedAttackPackage(package, blueHealth: 20));
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var attacker = group.FigureIds[0];
        var defender = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var attack = new
        {
            type = "attack.roll", attackerFigureId = attacker, targetFigureId = defender,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        };
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var first = await red.Apply(attack, token);
        Assert.False(Assert.Single(first.Action.Available, item => item.Type == "attack").Enabled);
        var damaged = await red.Apply(new { type = "figure.adjust", figureId = attacker, damage = 1 }, token);
        Assert.True(Assert.Single(damaged.Action.Available, item => item.Type == "attack").Enabled);
        var healed = await red.Apply(new { type = "figure.adjust", figureId = attacker, damage = -1 }, token);
        Assert.False(Assert.Single(healed.Action.Available, item => item.Type == "attack").Enabled);
        Assert.False((await red.Do(attack, token)).Ok);

        await red.Apply(new { type = "figure.adjust", figureId = attacker, damage = 1 }, token);
        var second = await red.Apply(attack, token);
        Assert.Equal(0, second.Action.ActionsLeft);
        Assert.Equal(2, second.Rolls.Count(roll => roll.AttackerFigureId == attacker));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("normal")]
    [InlineData("inserted")]
    [InlineData("ally")]
    [InlineData("skipped")]
    public async Task ActivationEndReadsOnlyAttacksRolledByTheActiveFigure(string attackKind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ownActivation = new ConditionExpr("compare")
        {
            Ref = "source.figure", Operator = "eq",
            Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
        };
        var noAttack = new ConditionExpr("compare")
        {
            Ref = "activation.hasAttacked", Operator = "eq", Value = JsonSerializer.SerializeToElement(false)
        };
        var reward = Effect("no-attack", "unit", Unit, RuleTiming.ActivationEnd,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("all") { All = [ownActivation, noAttack] }
        };
        var effects = new List<EffectDef> { reward };
        if (attackKind is "inserted" or "ally" or "skipped")
        {
            var target = attackKind == "ally" ? "ally" : "self";
            effects.Add(Effect("insert-attack", "unit", Unit, RuleTiming.ActivationStart,
                $$"""{"type":"insertAction","target":{"kind":"{{target}}"},"actionKind":"attack"}""")
                with { Conditions = ownActivation });
        }

        var room = await Create(http, token, [.. effects], package => NestedAttackPackage(package, blueHealth: 20));
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var ally = attackKind == "ally" ? (await Place(player, "p1", 2, 2, token)).FigureIds[0] : null;
        var attacker = group.FigureIds[0];
        var defender = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var table = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (attackKind == "normal")
        {
            table = await player.Apply(new
            {
                type = "attack.roll", attackerFigureId = attacker, targetFigureId = defender,
                attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
            }, token);
        }
        else if (attackKind is "inserted" or "ally" or "skipped")
            table = await player.Apply(Choose(table, attackKind == "skipped" ? "pass" : "attack"), token);

        while (table.Action.Choice is { } choice)
        {
            var option = choice.Options!.FirstOrDefault(candidate => candidate.Id == "finish") ?? choice.Options![0];
            table = await player.Apply(Choose(table, option.Id), token);
        }
        if (attackKind is "none" or "skipped")
            Assert.Empty(table.Rolls);
        else
            Assert.Equal(ally ?? attacker, Assert.Single(table.Rolls).AttackerFigureId);

        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.Equal(attackKind is "normal" or "inserted" ? 0 : 1,
            ended.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task EffectCanAllowANonHeroToAttackMoreThanOnceDuringItsActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("assault", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"damage","amount":1,"target":{"kind":"self"}},
                    {"type":"if","condition":{"type":"figureState","ref":"source.figure","state":"damaged"},
                     "then":[{"type":"allowMultipleAttacks","target":{"kind":"self"}}]}
                ]}
                """)
        ]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var defender = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var attacker = group.FigureIds[0];
        await player.Apply(new { type = "activation.start", groupId = group.Id }, token);

        var first = await player.Apply(new
        {
            type = "attack.roll", attackerFigureId = attacker, targetFigureId = defender,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        }, token);
        Assert.Equal(1, first.Action.ActionsLeft);
        Assert.True(first.Action.Available.Single(option => option.Type == "attack").Enabled);

        var second = await player.Apply(new
        {
            type = "attack.roll", attackerFigureId = attacker, targetFigureId = defender,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        }, token);
        Assert.Equal(0, second.Action.ActionsLeft);
        Assert.Equal(2, second.Rolls.Count(roll => roll.AttackerFigureId == attacker));
    }

    [Theory]
    [InlineData(true, 1, "activate", false, false)]
    [InlineData(true, 1, "activate", true, false)]
    [InlineData(true, 1, "@skip", false, false)]
    [InlineData(false, 1, null, false, false)]
    [InlineData(true, 0, null, false, false)]
    [InlineData(false, 1, "activate", false, true)]
    public async Task AttackReplacementChecksCandidatesAndUsesNewDefender(
        bool inReach, int balance, string? response, bool chooseFirst, bool ignoreRange)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var candidates = $$"""
            {"kind":"playerChoice","objectKind":"figure","seat":"p1","anchor":"attack.target",
             "range":1,"attackReplacement":true,"attackReplacementIgnoreRange":{{ignoreRange.ToString().ToLowerInvariant()}}}
            """;
        var replacement = new EffectDef("cover-protocol", 1, new("card", "p1-card-01"), "activated",
            [RuleTiming.AttackReplaceTarget], JsonSerializer.Deserialize<EffectOp[]>(chooseFirst
                ? $$"""
                    [{"type":"choose","choiceId":"cover","source":{{candidates}},"required":true,"prompt":"选择掩护棋子"},
                     {"type":"replaceAttackTarget","target":"choice.cover"{{(ignoreRange ? ",\"ignoreRange\":true" : "")}}}]
                    """
                : $$"""[{"type":"replaceAttackTarget","target":{{candidates}}{{(ignoreRange ? ",\"ignoreRange\":true" : "")}}}]""", Database.Json)!)
        {
            Cost = new("threat", 1),
            Conditions = new("hasTargets") { Target = JsonSerializer.Deserialize<TargetSpec>(candidates, Database.Json) }
        };
        var defense = Effect("field-armor", "unit", "p1-unit-2", RuleTiming.AttackDeclare,
            """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""") with
        {
            Conditions = new("compare")
            {
                Ref = "source.figure",
                Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "attack.target" })
            }
        };
        var room = await Create(http, token, [replacement, defense], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                "p2-unit-1" => unit with { Attack = new("melee", ["strike"]), Surges = [] },
                "p1-unit-2" => unit with { Figures = 1, Size = new(1, 2) },
                _ => unit
            }).ToArray(),
            Dice = package.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(new DieFace(die.Id == "strike" ? 2 : 0, 0, 0, 0, 0, 0, null),
                    die.Faces.Length).ToArray()
            }).ToArray()
        }, mode: "campaign");
        await using var commander = new TableSession(app);
        await using var scout = new TableSession(app);
        await commander.Join(room, "守卫", "p1", token);
        await scout.Join(room, "巡线员", "p2", token);
        var attacker = await Place(scout, "p2", 1, 1, token);
        var original = (await Place(commander, "p1", 2, 2, token)).FigureIds[0];
        var creation = await commander.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        var guard = creation.Groups[^1].FigureIds[0];
        await commander.Apply(new { type = "figure.move", figureId = guard, x = inReach ? 2 : 3, y = inReach ? 0 : 1 }, token);
        await commander.Apply(new { type = "card.add", zoneId = "p1-play", defId = "p1-card-01" }, token);
        await commander.Apply(new { type = "tracker.set", trackerId = "threat", value = balance }, token);
        await scout.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var view = await scout.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0], target = new { kind = "figure", id = original }
        }, token);
        if (response is not null)
        {
            Assert.Empty(view.Rolls);
            Assert.Equal("p1", view.Action.WaitingFor);
            view = await commander.View(item => item.Seq == view.Seq, token);
            view = await commander.Apply(Choose(view, response), token);
        }

        var replaced = response == "activate";
        if (replaced)
        {
            Assert.Equal(guard, Assert.Single(view.Action.Choice!.Options!).Id);
            view = await commander.Apply(Choose(view, guard), token);
            var cells = view.Action.Choice!.Options!;
            Assert.Equal(2, cells.Length);
            var cell = ignoreRange ? cells[0] : Assert.Single(cells, option => option.Cell == new Cell(2, 0));
            view = await commander.Apply(Choose(view, cell.Id), token);
        }

        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(replaced ? guard : original, roll.TargetFigureId);
        Assert.Equal(replaced ? (ignoreRange ? new Cell(3, 1) : new Cell(2, 0)) : new Cell(2, 2), roll.TargetCell);
        Assert.Equal(replaced ? 1 : 0, roll.Modifiers.Block);
        Assert.Equal(balance - (replaced ? 1 : 0), view.Trackers.Single(item => item.Id == "threat").Value);
        if (replaced)
        {
            var undone = await scout.Apply(new { type = "undo" }, token);
            Assert.Empty(undone.Rolls);
            Assert.Null(undone.Action.Choice);
            Assert.Equal(balance, undone.Trackers.Single(item => item.Id == "threat").Value);
        }
    }

    private static object Choose(TableView view, string optionId) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, seq = view.Seq,
        requestId = Guid.NewGuid().ToString()
    };

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("out-of-reach")]
    [InlineData("not-adjacent")]
    public async Task SupportCommandChecksAttackReplacementBeforeOfferingHand(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var response = Effect("intercept", "card", card, RuleTiming.AttackReplaceTarget,
            """{"type":"replaceAttackTarget","target":"source.figure"}""") with
        {
            Source = new("card", card) { CommandResponse = "support" },
            Conditions = new("hasTargets")
            {
                Target = new("adjacent") { ObjectKind = "figure", Anchor = "attack.target",
                    Relation = "self", AttackReplacement = true }
            }
        };
        var room = await Create(http, token, [response], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Health = 10,
                Attack = new("melee", ["strike"]), Surges = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var original = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        var first = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
        var second = (await Place(blue, "p2", mode switch
            { "not-adjacent" => 0, "out-of-reach" => 3, _ => 2 }, 2, token)).FigureIds[0];
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = original } }, token);
        if (mode is "play" or "skip")
        {
            Assert.Empty(view.Rolls);
            Assert.Null(view.Action.Choice!.Options);
            var prompt = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Equal(new[] { "@skip", second }.Order(), prompt.Action.Choice!.Options!.Select(o => o.Id).Order());
            view = await blue.Apply(Choose(prompt, mode == "play" ? second : "@skip"), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode == "play" ? second : original, Assert.Single(view.Rolls).TargetFigureId);
        Assert.Equal(0, view.Figures.Single(f => f.Id == first).Damage);
        Assert.Equal(mode == "play" ? 1 : 0, view.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p2-discard").Cards);
    }

    [Theory]
    [InlineData(4, false, false)]
    [InlineData(4, false, true)]
    [InlineData(2, false, false)]
    [InlineData(2, true, false)]
    public async Task DamageResponsesFinishBeforePushingTheSelectedSmallFigure(int health, bool recover, bool large)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var hit = Effect("training-charge", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"chooseTargets","target":{"kind":"enemy","anchor":"source.figure","range":2},
             "maxCount":1,"storeAs":"selected","prompt":"选择撞击目标"}
            """,
            """
            {"type":"damage","target":{"kind":"context","selector":"selected"},"amount":2}
            """,
            """
            {"type":"move","target":{"kind":"context","selector":"selected","objectKind":"figure","baseSize":{"w":1,"h":1}},
             "mode":"push","points":1,"requireCandidate":true,
             "destination":{"kind":"playerChoice","objectKind":"space"}}
            """,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var before = Effect("brace", "unit", Enemy, RuleTiming.FigureBeforeDefeat,
            """
            {"type":"choose","choiceId":"brace","source":[{"id":"recover","label":"恢复"}],
             "required":false,"prompt":"是否恢复伤害"}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.brace","operator":"eq","value":"recover"},
             "then":[{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":1}]}]}
            """) with
        {
            Mode = "replacement",
            Conditions = new("compare") { Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "defeat.figure" }) }
        };
        var after = Effect("report-loss", "unit", Enemy, RuleTiming.FigureDefeated,
            """
            {"type":"choose","choiceId":"report","source":[{"id":"report","label":"报告"}],
             "required":true,"prompt":"报告棋子离场"}
            """) with
        {
            Conditions = new("compare") { Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "defeat.figure" }) }
        };
        var room = await Create(http, token, [hit, before, after], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Enemy
                ? unit with { Figures = 1, Health = health, Size = large ? new(2, 1) : unit.Size }
                : unit with { Figures = 1 }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var mover = await Place(red, "p1", 1, 1, token);
        var selected = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var other = (await Place(red, "p2", 1, 2, token)).FigureIds[0];
        var view = await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        Assert.Contains(view.Action.Choice!.Options!, option => option.Id == other);
        view = await red.Apply(Choose(view, selected), token);
        if (health == 2)
        {
            Assert.Equal("p2", view.Action.WaitingFor);
            var pending = await blue.View(table => table.You == "p2"
                && table.Action.Choice?.Prompt?.EndsWith("是否恢复伤害", StringComparison.Ordinal) == true, token);
            Assert.Equal(0, VictoryPoints(pending));
            Assert.False(pending.Figures.Single(figure => figure.Id == selected).Defeated);
            view = await blue.Apply(Choose(pending, recover ? "recover" : "@skip"), token);
            if (!recover)
            {
                Assert.True(view.Action.Choice?.Prompt?.EndsWith("报告棋子离场", StringComparison.Ordinal) == true);
                Assert.Equal(0, VictoryPoints(view));
                Assert.True(view.Figures.Single(figure => figure.Id == selected).Defeated);
                view = await blue.Apply(Choose(view, "report"), token);
            }
        }

        var pushed = !large && (health > 2 || recover);
        if (pushed)
        {
            var pending = view.Action.Choice?.Options?.Any(option => option.Id == "cell:3:1") == true
                ? view
                : await red.View(table => table.Seq == view.Seq && table.You == "p1"
                    && table.Action.Choice?.Options?.Any(option => option.Id == "cell:3:1") == true, token);
            Assert.Contains(pending.Action.Choice!.Options!, option => option.Id == "cell:3:1" && option.Cell is { X: 3, Y: 1 });
            Assert.Equal(0, VictoryPoints(pending));
            view = await red.Apply(Choose(pending, "cell:3:1"), token);
            var moved = view.Figures.Single(figure => figure.Id == selected);
            Assert.Equal((3, 1), (moved.X, moved.Y));
            Assert.Equal(recover ? 1 : 2, moved.Damage);
        }

        Assert.Null(view.Action.Choice);
        // 完成全部响应后才拿到效果的 1 分。目标组全灭时另加 5 分部署费。
        Assert.Equal(health == 2 && !recover ? 6 : 1, VictoryPoints(view));
        var bystander = view.Figures.Single(figure => figure.Id == other);
        Assert.Equal((1, 2, 0), (bystander.X, bystander.Y, bystander.Damage));
        var undone = await red.Apply(new { type = "undo" }, token);
        var restored = undone.Figures.Single(figure => figure.Id == selected);
        Assert.False(restored.Defeated);
        Assert.Equal((2, 1, 0), (restored.X, restored.Y, restored.Damage));
        Assert.Equal(0, VictoryPoints(undone));

        static int VictoryPoints(TableView table) => table.Trackers.Single(tracker => tracker.Id == "vp-p1").Value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefeatResponseMovesBeforeContinuingTheOriginalAttack(bool stopOnEntry)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reaction = Effect("cover", "unit", Enemy, RuleTiming.FigureDefeated, """
            {"type":"sequence","operations":[
                {"type":"choose","choiceId":"cover","source":[{"id":"advance","label":"前进"}],
                 "required":false,"prompt":"是否支援"},
                {"type":"if","condition":{"type":"compare","ref":"choice.cover","operator":"eq","value":"advance"},
                 "then":[
                    {"type":"move","mode":"voluntarySpaces","target":{"kind":"self"},"points":2,
                     "resolveMovementHooks":true,"destination":{"kind":"playerChoice","objectKind":"space"}},
                    {"type":"extraAttack","attacker":{"kind":"self"},"target":{"kind":"range","range":1,
                     "objectKind":"figure","relation":"enemy"}}]}
            ]}
            """) with
        {
            Limits = new(PerRound: 1),
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                    {"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":{"ref":"source.seat"}},
                    {"type":"compare","ref":"defeat.figure","operator":"neq","value":{"ref":"source.figure"}},
                    {"type":"hasTargets","target":{"kind":"self","anchor":"defeat.origin","range":3}}
                ]}
                """, Database.Json)
        };
        var entered = stopOnEntry
            ? Effect("halt", "scenario", "supplies", RuleTiming.FigureEnterSpace,
                """{"type":"applyCondition","conditionId":"stun","target":{"kind":"context","selector":"movement.figure"}}""")
            : Reward("step", "scenario", "supplies", "p2", "支援棋子进格")
                with { Timing = [RuleTiming.FigureEnterSpace] };
        var room = await Create(http, token, [reaction, entered], package =>
        {
            var configured = NestedAttackPackage(package, redHealth: 20, blueHealth: 2);
            return configured with { Conditions = [.. configured.Conditions, new("stun", "眩晕", "#8866aa")] };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var casualty = (await Place(blue, "p2", 1, 2, token)).FigureIds[0];
        var responder = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        var attack = await red.Do(new
        {
            type = "attack.declare", attackerFigureId = redGroup.FigureIds[0], target = new { kind = "figure", id = casualty }
        }, token);
        Assert.True(attack.Ok, attack.Error);
        var offer = await blue.View(view => view.Seq == attack.Seq && view.Action.Choice?.Kind == "effect", token);
        var move = await blue.Apply(Choose(offer, "advance"), token);
        Assert.Contains(move.Action.Choice!.Options!, option => option.Id == "cell:2:1");
        var final = await blue.Apply(Choose(move, "cell:2:1"), token);
        Assert.Null(final.Action.Choice);
        Assert.Equal(stopOnEntry ? 1 : 2, final.Rolls.Count(roll => roll.Applied));
        Assert.Equal(2, final.Figures.Single(figure => figure.Id == responder).X);
        Assert.Equal(!stopOnEntry, final.Rolls.Any(roll => roll.AttackerFigureId == responder));
        Assert.True(final.Figures.Single(figure => figure.Id == casualty).Defeated);
    }

    [Theory]
    [InlineData("cell:2:1", true, 2)]
    [InlineData("attack", true, 1)]
    [InlineData("pass", true, 1)]
    [InlineData(null, false, 1)]
    public async Task FriendlyDefeatCanTriggerMoveThenAttack(string? option, bool friendly, int expectedX)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reaction = Effect("cover", "unit", Unit, RuleTiming.FigureDefeated, """
            {"type":"insertAction","target":{"kind":"self"},"actionKind":"moveThenAttack","points":1,
                "attack":{"type":"ranged","dice":["aim"],"rerolls":0},"surges":[],
                "attackModifiers":{"accuracy":3,"pierce":2,"defenseDice":["guard"]}}
            """) with
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                    {"type":"compare","ref":"defeat.figure.owner","operator":"eq","value":{"ref":"source.seat"}},
                    {"type":"compare","ref":"defeat.figure","operator":"neq","value":{"ref":"source.figure"}},
                    {"type":"tag","ref":"defeat.figure","tag":"scout"},
                    {"type":"hasTargets","target":{"kind":"self","anchor":"defeat.origin","range":1}}
                ]}
                """, Database.Json)
        };
        var relation = friendly ? "ally" : "enemy";
        var exercise = Effect("withdraw-scout", "unit", Unit, RuleTiming.ActivationStart,
            $$$"""{"type":"defeat","target":{"kind":"range","range":1,"objectKind":"figure","relation":"{{{relation}}}"}}""") with
        {
            Conditions = new("compare")
            {
                Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
            }
        };
        var room = await Create(http, token, [reaction, exercise], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Notes = "scout" },
                Enemy => unit with { Notes = "scout", Defense = ["guard"] },
                _ => unit
            }).ToArray(),
            Dice = package.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(die.Id switch
                {
                    "aim" => new DieFace(2, 0, 0, 0, 0, 0, null),
                    "guard" => new DieFace(0, 0, 0, 2, 0, 0, null),
                    _ => new DieFace(0, 0, 0, 0, 0, 0, null)
                }, 6).ToArray()
            }).ToArray()
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app, Guid.NewGuid().ToString());
        await player.Join(room, "红方", "p1", token);
        await opponent.Join(room, "蓝方", "p2", token);
        var actor = await Place(player, "p1", 1, 1, token);
        var casualty = friendly ? await Place(player, "p1", 1, 2, token) : await Place(opponent, "p2", 1, 2, token);
        var enemy = await Place(opponent, "p2", 3, 1, token);

        var view = await player.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var actorId = actor.FigureIds[0];
        var casualtyId = casualty.FigureIds[0];
        Assert.True(view.Figures.Single(figure => figure.Id == casualtyId).Defeated);
        if (option is not null)
        {
            Assert.Equal("action.inserted", view.Action.Choice?.Kind);
            player.ConfirmAttacks = false;
            view = await player.Apply(Choose(view, option), token);
            if (option == "cell:2:1")
            {
                Assert.Equal("attack.confirm", view.Action.Choice?.Kind);
                Assert.Empty(view.Rolls);
                Assert.Equal(2, view.Activation!.ActionsLeft);
                var waiting = await opponent.View(v => v.Action.Choice?.Attack is not null, token);
                Assert.Equal(view.Action.Choice!.Attack, waiting.Action.Choice!.Attack);
                Assert.Null(waiting.Action.Choice.Options);
                view = await player.Apply(Choose(view, "attack"), token);
            }
            while (view.Action.Choice is { } choice)
            {
                Assert.NotEqual("action.inserted", choice.Kind);
                view = await player.Apply(Choose(view, choice.Options!.Last().Id), token);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(expectedX, view.Figures.Single(figure => figure.Id == actorId).X);
        Assert.Equal(2, view.Activation!.ActionsLeft);
        if (option is "attack" or "cell:2:1")
        {
            var roll = Assert.Single(view.Rolls);
            Assert.True(roll.Applied);
            Assert.Equal(actorId, roll.AttackerFigureId);
            Assert.Equal(enemy.FigureIds[0], roll.Target?.Id);
            Assert.Equal(3, roll.Modifiers.Accuracy);
            Assert.Equal(2, roll.Modifiers.Pierce);
            Assert.Equal(2, roll.Dice.Count(die => die.Pool == "defense" && die.DieId == "guard"));
            Assert.True(roll.Tally!.Hit);
            Assert.Equal(0, roll.Tally.NetDamage);
        }
        else
            Assert.Empty(view.Rolls);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.False(undone.Figures.Single(figure => figure.Id == casualtyId).Defeated);
        Assert.Equal(1, undone.Figures.Single(figure => figure.Id == actorId).X);
        Assert.Empty(undone.Rolls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsertedAttackUsesDefeatedFiguresAttackPool(bool hasPool)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reaction = Effect("borrow-attack", "unit", Unit, RuleTiming.FigureDefeated, """
            {"type":"insertAction","target":{"kind":"self"},"actionKind":"attack","attackFrom":"defeat.figure",
             "surges":[{"cost":1,"damage":2,"pierce":0,"textZh":"校准射击"}]}
            """) with
        {
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                    {"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},
                    {"type":"hasTargets","target":{"kind":"self","anchor":"defeat.origin","range":1}}
                ]}
                """, Database.Json)
        };
        var exercise = Effect("remove-target", "unit", Unit, RuleTiming.ActivationStart, """
            {"type":"defeat","target":{"kind":"range","range":1,"objectKind":"figure","relation":"enemy"}}
            """);
        var room = await Create(http, token, [exercise, reaction], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Attack = new("melee", ["strike"]) },
                Enemy => unit with { Attack = new("ranged", hasPool ? ["aim", "aim"] : []) },
                _ => unit
            }).ToArray(),
            Dice = package.Dice.Select(die => die.Id == "aim"
                ? die with { Faces = Enumerable.Repeat(new DieFace(0, 1, 4, 0, 0, 0, null), 6).ToArray() }
                : die).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app, Guid.NewGuid().ToString());
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var casualty = (await Place(blue, "p2", 1, 2, token)).FigureIds[0];
        var target = (await Place(blue, "p2", 3, 1, token)).FigureIds[0];
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.True(view.Figures.Single(figure => figure.Id == casualty).Defeated);
        if (!hasPool)
        {
            Assert.Null(view.Action.Choice);
            Assert.Empty(view.Rolls);
            return;
        }

        Assert.Equal("action.inserted", view.Action.Choice?.Kind);
        view = await red.Apply(Choose(view, "attack"), token);
        var surge = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal("surge", surge.Kind);
        view = await red.Apply(Choose(view, Assert.Single(surge.Options!, item => item.Label.Contains("校准射击")).Id), token);
        if (view.Action.Choice is { Kind: "surge" })
            view = await red.Apply(Choose(view, "finish"), token);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(actor.FigureIds[0], roll.AttackerFigureId);
        Assert.Equal(target, roll.Target?.Id);
        Assert.True(roll.Measure!.Ranged);
        Assert.Equal(["aim", "aim"], roll.Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
        Assert.Equal(2, roll.Tally!.Damage);
        Assert.Equal(2, view.Activation!.ActionsLeft);
    }

    [Theory]
    [InlineData("ranged", "aim")]
    [InlineData("melee", "strike")]
    [InlineData(null, null)]
    public async Task ExtraAttackCanBorrowTheSelectedTargetsAttack(string? type, string? dieId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("borrow-target-attack", "unit", Unit, RuleTiming.EffectActivate, """
            {"type":"extraAttack","attacker":{"kind":"self"},"attackFrom":"target",
             "target":{"kind":"playerChoice","objectKind":"figure","relation":"enemy","range":1}}
            """) with { Mode = "activated", Cost = new("action", 1) };
        var room = await Create(http, token, [effect], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Figures = 1, Attack = new("ranged", ["aim", "aim"]) },
                Enemy => unit with { Figures = 1, Attack = new(type ?? "ranged", dieId is null ? [] : [dieId]) },
                "p2-unit-2" => unit with { Figures = 1, Attack = new("melee", []) },
                _ => unit
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var attacker = Assert.Single(group.FigureIds);
        var target = Assert.Single((await Place(blue, "p2", 1, 2, token)).FigureIds);
        var created = await blue.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        var bystander = Assert.Single(created.Groups[^1].FigureIds);
        await blue.Apply(new { type = "figure.move", figureId = bystander, x = 2, y = 1 }, token);

        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (dieId is null)
        {
            Assert.DoesNotContain(view.Action.Available, option => option.Type == "effect.activate");
            Assert.Equal(2, view.Action.ActionsLeft);
            return;
        }

        var action = Assert.Single(view.Action.Available, option => option.Type == "effect.activate");
        view = await red.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        Assert.Equal(target, Assert.Single(view.Action.Choice!.Options!).Id);
        view = await red.Apply(Choose(view, target), token);
        var roll = Assert.Single(view.Rolls, item => item.AttackerFigureId == attacker);
        Assert.Equal(target, roll.Target?.Id);
        Assert.Equal(type == "ranged", roll.Measure!.Ranged);
        Assert.Equal(dieId, Assert.Single(roll.Dice, die => die.Pool == "attack").DieId);
        Assert.Equal(1, view.Action.ActionsLeft);
    }

    [Theory]
    [InlineData(null, false, null)]
    [InlineData("melee", false, null)]
    [InlineData("ranged", true, null)]
    [InlineData("ranged", false, "@skip")]
    [InlineData("ranged", false, "pay")]
    public async Task BorrowedAttackChecksLegalityBeforePayingAndResumesParentAttack(
        string? attackType, bool restrictTarget, string? decision)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var target = restrictTarget
            ? ""","target":{"kind":"range","range":1,"objectKind":"figure","relation":"enemy"}"""
            : "";
        var reaction = Effect("borrow-attack", "unit", Enemy, RuleTiming.FigureDefeated, $$"""
            {"type":"extraAttack","attacker":{"kind":"self"},"attackFrom":"defeat.figure",
             "attackModifiers":{"accuracy":3,"pierce":1},
             "surges":[{"cost":1,"damage":2,"textZh":"校准射击"}]{{target}}}
            """) with
        {
            Cost = new(null, 0) { Strain = 2, Optional = true },
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                    {"type":"compare","ref":"defeat.figure.owner","operator":"neq","value":{"ref":"source.seat"}},
                    {"type":"hasTargets","target":{"kind":"self","anchor":"defeat.origin","range":1}}
                ]}
                """, Database.Json)
        };
        var onAction = Effect("finish-action", "scenario", "supplies", RuleTiming.AfterAction,
            """{"type":"resource","target":"p1","resourceId":"threat","delta":1}""");
        var room = await Create(http, token, [reaction, onAction], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Enemy => unit with { Figures = 1, Strain = 2, Attack = new("melee", ["strike"]) },
                Unit => unit with { Health = 3, Attack = new(attackType ?? "ranged", attackType is null ? [] : ["aim", "aim"]) },
                _ => unit
            }).ToArray(),
            Dice = package.Dice.Select(die => die with
            {
                Faces = Enumerable.Repeat(die.Id switch
                {
                    "strike" => new DieFace(3, 0, 0, 0, 0, 0, null),
                    "aim" => new DieFace(0, 1, 4, 0, 0, 0, null),
                    _ => new DieFace(0, 0, 0, 0, 0, 0, null)
                }, 6).ToArray()
            }).ToArray()
        }, mode: "campaign");
        await using var hero = new TableSession(app, Guid.NewGuid().ToString());
        await using var guard = new TableSession(app);
        await guard.Join(room, "守卫", "p1", token);
        await hero.Join(room, "巡线员", "p2", token);
        var actor = await Place(hero, "p2", 1, 1, token);
        var attacker = actor.FigureIds[0];
        var casualty = (await Place(guard, "p1", 1, 2, token)).FigureIds[0];
        var survivor = (await Place(guard, "p1", 3, 1, token)).FigureIds[0];
        await hero.Apply(new { type = "activation.start", groupId = actor.Id }, token);

        var view = await hero.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker, target = new { kind = "figure", id = casualty }
        }, token);
        Assert.True(view.Figures.Single(figure => figure.Id == casualty).Defeated);
        Assert.Equal(0, Strain(view));
        if (decision is not null)
        {
            Assert.Equal("effect", view.Action.Choice?.Kind);
            Assert.Equal(0, Threat(view));
            var pay = Assert.Single(view.Action.Choice!.Options!, option => option.Id == "pay");
            Assert.Equal($"{actor.Label}支付 2 点疲劳（0 → 2/2）", pay.Label);
            Assert.Contains(view.Action.Choice.Options!, option => option.Id == "@skip");
            var other = await guard.View(item => item.Seq == view.Seq && item.Action.WaitingFor == "p2", token);
            Assert.Null(other.Action.Choice?.Options);
            view = await hero.Apply(Choose(view, decision), token);
        }

        if (decision == "pay")
        {
            Assert.Equal(2, Strain(view));
            Assert.Equal(0, Threat(view));
            var surge = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal("surge", surge.Kind);
            view = await hero.Apply(Choose(view, Assert.Single(surge.Options!, option => option.Label.Contains("校准射击")).Id), token);
            if (view.Action.Choice is { Kind: "surge" })
                view = await hero.Apply(Choose(view, "finish"), token);
            var roll = Assert.Single(view.Rolls, roll => roll.Target?.Id == survivor);
            Assert.True(roll.Applied);
            Assert.True(roll.Measure!.Ranged);
            Assert.Equal(3, roll.Modifiers.Accuracy);
            Assert.Equal(1, roll.Modifiers.Pierce);
            var original = Assert.Single(view.Rolls, roll => roll.Target?.Id == casualty);
            Assert.Equal(0, original.Modifiers.Accuracy);
            Assert.Equal(0, original.Modifiers.Pierce);
            Assert.Equal(["aim", "aim"], roll.Dice.Where(die => die.Pool == "attack").Select(die => die.DieId));
            Assert.Equal(2, view.Figures.Single(figure => figure.Id == survivor).Damage);
        }
        else
        {
            Assert.Equal(0, Strain(view));
            Assert.Equal(casualty, Assert.Single(view.Rolls).Target?.Id);
        }

        Assert.Null(view.Action.Choice);
        Assert.Equal(1, Threat(view));
        Assert.Equal(1, view.Activation!.ActionsLeft);

        int Strain(TableView table) => table.Figures.Single(figure => figure.Id == attacker).Strain;
        static int Threat(TableView table) => table.Trackers.Single(tracker => tracker.Id == "threat").Value;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task DefeatChoiceOnlyOffersSurvivingFiguresFromTheSameGroup(int survivors, bool ownerOnly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var target = new TargetSpec("playerChoice") { Relation = "ally", SameGroupAs = "defeat.figure" };
        var room = await Create(http, token,
        [
            Effect("practice", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"defeat","target":{"kind":"self"}}""") with
            {
                Conditions = new("compare")
                {
                    Ref = "source.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
                }
            },
            Effect("rally", "unit", Unit, RuleTiming.FigureDefeated,
                """{"type":"applyCondition","conditionId":"stalled"}""") with
            {
                Visibility = ownerOnly ? "owner" : "all",
                Target = target,
                Conditions = new("all")
                {
                    All =
                    [
                        new("compare")
                        {
                            Ref = "source.figure", Operator = "eq",
                            Value = JsonSerializer.SerializeToElement(new { @ref = "defeat.figure" })
                        },
                        new("hasTargets") { Target = target }
                    ]
                }
            }
        ]);

        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var otherGroup = await Place(player, "p1", 5, 1, token);
        var candidates = group.FigureIds.Skip(1).Take(survivors).ToArray();
        for (var index = 1; index < group.FigureIds.Length; index++)
        {
            var figureId = group.FigureIds[index];
            await player.Apply(new { type = "figure.move", figureId, x = 1 + index, y = 1 }, token);
            if (index > survivors)
                await player.Apply(new { type = "figure.defeat", figureId }, token);
        }

        var defeatedId = group.FigureIds[0];
        var view = await player.Apply(new { type = "activation.start", groupId = group.Id, figureId = defeatedId }, token);
        Assert.True(view.Figures.Single(figure => figure.Id == defeatedId).Defeated);
        if (survivors > 1 || ownerOnly)
        {
            var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
            Assert.Equal(candidates.Order(StringComparer.Ordinal), choice.Options!.Select(option => option.Id));
            view = await player.Apply(Choose(view, candidates[0]), token);
        }
        if (survivors > 0)
            Assert.Equal(candidates[0], Assert.Single(view.Figures, figure => figure.Conditions.Contains("stalled")).Id);
        if (survivors == 1 && !ownerOnly)
        {
            var label = view.Figures.Single(figure => figure.Id == candidates[0]).Label;
            Assert.Single(view.Log, entry => entry.Text.Contains($"选择了「{label}"));
        }
        Assert.Null(view.Action.Choice);
        Assert.Empty(view.Figures.Single(figure => figure.Id == otherGroup.FigureIds[0]).Conditions);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.False(undone.Figures.Single(figure => figure.Id == defeatedId).Defeated);
        Assert.All(undone.Figures, figure => Assert.Empty(figure.Conditions));
    }

    [Fact]
    public async Task RecoverFromChosenFiguresRemainingHealthBeforeDefeatingIt()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await Create(http, token,
        [
            Effect("salvage-repair", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"choose","choiceId":"salvage","required":true,"prompt":"选择回收目标",
                     "source":{"kind":"enemy","anchor":"source.figure","range":1,"objectKind":"figure"}},
                    {"type":"forEachTarget","target":{"kind":"context","selector":"choice.salvage"},"limit":1,
                     "operations":[
                        {"type":"recover","target":{"kind":"self"},"resource":"damage",
                         "amount":{"ref":"iteration.target.remainingHealth"}},
                        {"type":"defeat"}
                     ]}
                ]}
                """)
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id is Unit or Enemy
                ? unit with { Figures = 1, Health = 8 }
                : unit).ToArray()
        });

        await using var player = new TableSession(app);
        await player.Join(roomId, "红方", "p1", token);
        var source = await Place(player, "p1", 1, 1, token);
        var sourceId = source.FigureIds[0];
        var selected = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var other = (await Place(player, "p2", 1, 2, token)).FigureIds[0];
        await player.Apply(new { type = "figure.adjust", figureId = sourceId, damage = 7 }, token);
        await player.Apply(new { type = "figure.adjust", figureId = selected, damage = 5 }, token);
        await player.Apply(new { type = "figure.adjust", figureId = other, damage = 2 }, token);

        var view = await player.Apply(new { type = "activation.start", groupId = source.Id }, token);
        Assert.Equal(new[] { selected, other }.Order(), view.Action.Choice!.Options!.Select(option => option.Id).Order());
        view = await player.Apply(Choose(view, selected), token);

        Assert.Null(view.Action.Choice);
        Assert.Equal(4, view.Figures.Single(figure => figure.Id == sourceId).Damage);
        Assert.True(view.Figures.Single(figure => figure.Id == selected).Defeated);
        var untouched = view.Figures.Single(figure => figure.Id == other);
        Assert.False(untouched.Defeated);
        Assert.Equal(2, untouched.Damage);
    }

    [Fact]
    public async Task SelectedTargetsResolveInPlayerOrderWithEachOptionAvailableOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await Create(http, token,
        [
            Effect("training-sequence", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"chooseTargets","target":{"kind":"enemy","anchor":"source.figure","range":1},
                     "maxCount":3,"storeAs":"selected","prompt":"选择演习目标"},
                    {"type":"forEachTarget","target":{"kind":"context","selector":"selected"},
                     "limit":3,"order":"selection","operations":[
                        {"type":"choose","choiceId":"drill","oncePerOption":true,"required":false,
                         "prompt":"选择演习项目","source":[{"id":"light","label":"轻击"},{"id":"heavy","label":"重击"}]},
                        {"type":"if","condition":{"type":"compare","ref":"choice.drill","operator":"eq","value":"light"},
                         "then":[{"type":"damage","amount":1}]},
                        {"type":"if","condition":{"type":"compare","ref":"choice.drill","operator":"eq","value":"heavy"},
                         "then":[{"type":"damage","amount":2}]}
                     ]}
                ]}
                """)
        ], package => NestedAttackPackage(package));
        await using var player = new TableSession(app);
        await player.Join(roomId, "红方", "p1", token);
        var mover = await Place(player, "p1", 1, 1, token);
        var first = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var second = (await Place(player, "p2", 1, 2, token)).FigureIds[0];
        var third = (await Place(player, "p2", 0, 1, token)).FigureIds[0];
        var selected = new[] { first, second, third }.OrderDescending(StringComparer.Ordinal).ToArray();
        var view = await player.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        foreach (var id in selected)
            view = await player.Apply(Choose(view, id), token);

        Assert.Equal(new[] { "light", "heavy", "@skip" }, view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "light"), token);
        Assert.Equal(new[] { "heavy", "@skip" }, view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "@skip"), token);
        Assert.Equal(new[] { "heavy", "@skip" }, view.Action.Choice!.Options!.Select(option => option.Id));
        view = await player.Apply(Choose(view, "heavy"), token);

        Assert.Null(view.Action.Choice);
        Assert.Equal(1, view.Figures.Single(figure => figure.Id == selected[0]).Damage);
        Assert.Equal(0, view.Figures.Single(figure => figure.Id == selected[1]).Damage);
        Assert.Equal(2, view.Figures.Single(figure => figure.Id == selected[2]).Damage);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.All(undone.Figures, figure => Assert.Equal(0, figure.Damage));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MultipleSelectedTargetsShareOneRoll(int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await Create(http, token,
        [
            Effect("training-sweep", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"chooseTargets","target":{"kind":"enemy","anchor":"source.figure","range":1},
                     "maxCount":2,"storeAs":"selected","prompt":"选择演习目标"},
                    {"type":"if","condition":{"type":"hasTargets","target":{"kind":"context","selector":"selected"}},
                     "then":[
                        {"type":"roll","dice":["strike"],"storeAs":"sweep"},
                        {"type":"forEachTarget","target":{"kind":"context","selector":"selected"},"limit":2,
                         "operations":[{"type":"damage","amount":{"ref":"sweep.damage"}}]}
                     ]}
                ]}
                """)
        ], package => NestedAttackPackage(package));

        await using var player = new TableSession(app);
        await player.Join(roomId, "红方", "p1", token);
        var mover = await Place(player, "p1", 1, 1, token);
        var first = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var second = (await Place(player, "p2", 1, 2, token)).FigureIds[0];
        var third = (await Place(player, "p2", 0, 1, token)).FigureIds[0];
        var view = await player.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        Assert.Equal(new[] { first, second, third, "@skip" }.Order(),
            view.Action.Choice!.Options!.Select(option => option.Id).Order());
        if (count > 0)
        {
            view = await player.Apply(Choose(view, first), token);
            Assert.Empty(view.Rolls);
            Assert.Equal(new[] { second, third, "@skip" }.Order(),
                view.Action.Choice!.Options!.Select(option => option.Id).Order());
        }
        view = await player.Apply(Choose(view, count == 2 ? second : "@skip"), token);

        Assert.Null(view.Action.Choice);
        Assert.Equal(count > 0 ? 1 : 0, view.Rolls.Count);
        Assert.Equal(count > 0 ? 2 : 0, view.Figures.Single(figure => figure.Id == first).Damage);
        Assert.Equal(count == 2 ? 2 : 0, view.Figures.Single(figure => figure.Id == second).Damage);
        Assert.Equal(0, view.Figures.Single(figure => figure.Id == third).Damage);
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Rolls);
        Assert.All(undone.Figures, figure => Assert.Equal(0, figure.Damage));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task MassivePushUsesPlacementOnlyWhenLargeBaseCannotSlide(bool canSlide, bool respond)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, respond ? [ExitResponse(card)] : [], package =>
        {
            var map = package.Maps[0];
            var terrain = Enumerable.Repeat(new string('x', map.Width), map.Height).ToArray();
            // 横向底座只有向右能推出去。封住右边后，剩下两个并列的纵向放置位置。
            terrain[1] = terrain[3] = "xxx." + terrain[1][4..];
            terrain[2] = (canSlide ? "x...." : "x...x") + terrain[2][5..];
            var configured = respond ? NestedAttackPackage(package, blueHealth: 20) : package;
            return configured with
            {
                Conditions = [.. package.Conditions, new("stun", "眩晕", "#8866aa")],
                Cards = package.Cards.Select(c => c.Id == card ? c with
                    { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
                Maps = [map with { Terrain = terrain, Edges = [] }, .. package.Maps.Skip(1)],
                Units = configured.Units.Select(unit => unit.Id switch
                {
                    Unit => unit with { Massive = true, Figures = 1 },
                    Enemy => unit with { Size = new(2, 1), Figures = 1 },
                    _ => unit
                }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var mover = await Place(red, "p1", 1, 2, token);
        var occupant = (await Place(blue, "p2", 2, 2, token)).FigureIds[0];
        if (respond)
            await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new { type = "figure.move", figureId = mover.FigureIds[0], x = 2, y = 2 }, token);
        if (!canSlide)
        {
            var waiting = await blue.View(view => view.Seq == moved.Seq &&
                view.Action.Choice?.Kind == "figure.massivePush", token);
            var options = waiting.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            var chosen = Assert.Single(options, option => option.Cell is { X: 3, Y: 1 });
            moved = await blue.Apply(Choose(waiting, chosen.Id), token);
        }
        if (respond)
        {
            var prompt = canSlide ? moved : await red.View(v => v.Seq == moved.Seq && v.Action.Choice?.Options is not null, token);
            Assert.Equal(2, prompt.Figures.Single(f => f.Id == occupant).X);
            moved = await red.Apply(Choose(prompt, mover.FigureIds[0]), token);
            if (moved.Action.Choice?.Kind == "attack.cell")
                moved = await red.Apply(Choose(moved, moved.Action.Choice.Options!.First().Id), token);
            Assert.Null(moved.Action.Choice);
            Assert.Single(moved.Rolls);
            Assert.Contains("stun", moved.Figures.Single(f => f.Id == mover.FigureIds[0]).Conditions);
        }
        var after = moved.Figures.Single(item => item.Id == occupant);
        Assert.Equal(3, after.X);
        Assert.Equal(canSlide ? 2 : 1, after.Y);
        Assert.Equal(canSlide ? (2, 1) : (1, 2), (after.W, after.H));
        Assert.Equal(0, moved.Action.MovementPoints);
        var undone = await red.Apply(new { type = "undo" }, token);
        var before = undone.Figures.Single(item => item.Id == occupant);
        Assert.Equal((2, 1), (before.W, before.H));
        Assert.Equal(2, before.X);
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MassiveMovementDamagesOccupantBeforeDisplacement(bool lethal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await Create(http, token,
        [
            Effect("training-overlap", "unit", Unit, RuleTiming.FigureBeforeDisplacement, """
                {"type":"forEachTarget","target":{"kind":"context","selector":"movement.overlappingFigures"},
                 "limit":8,"operations":[{"type":"damage","amount":1}]}
                """) with
            {
                Conditions = new("compare") { Ref = "movement.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            }
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Massive = true },
                Enemy => unit with { Health = lethal ? 1 : 8 },
                _ => unit
            }).ToArray()
        });

        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var mover = await Place(red, "p1", 1, 1, token);
        var figureId = mover.FigureIds[0];
        var occupant = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new { type = "figure.move", figureId, x = 2, y = 1 }, token);
        if (!lethal)
        {
            var waiting = await blue.View(view => view.Seq == moved.Seq &&
                view.Action.Choice?.Kind == "figure.massivePush", token);
            Assert.Equal(1, waiting.Figures.Single(figure => figure.Id == occupant).Damage);
            Assert.Equal(1, waiting.Figures.Single(figure => figure.Id == figureId).X);
            var option = Assert.Single(waiting.Action.Choice!.Options!, item => item.Cell is { X: 3, Y: 1 });
            moved = await blue.Apply(Choose(waiting, option.Id), token);
            Assert.Equal(3, moved.Figures.Single(figure => figure.Id == occupant).X);
        }

        Assert.Null(moved.Action.Choice);
        Assert.Equal(lethal, moved.Figures.Single(figure => figure.Id == occupant).Defeated);
        Assert.Equal(2, moved.Figures.Single(figure => figure.Id == figureId).X);
        Assert.Equal(0, moved.Action.MovementPoints);
        var undone = await red.Apply(new { type = "undo" }, token);
        var restored = undone.Figures.Single(figure => figure.Id == occupant);
        Assert.Equal(0, restored.Damage);
        Assert.False(restored.Defeated);
        Assert.Equal(2, restored.X);
        Assert.Equal(1, undone.Figures.Single(figure => figure.Id == figureId).X);
        Assert.Equal(ready.Action.MovementPoints, undone.Action.MovementPoints);
    }

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("lethal")]
    [InlineData("large")]
    [InlineData("deploy")]
    [InlineData("opponent")]
    public async Task MoverCommandResolvesBeforeDisplacementAndExcludesDeployment(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var target = new TargetSpec("context")
        {
            ObjectKind = "figure", Selector = "movement.overlappingFigures", BaseSize = new(1, 1)
        };
        var effect = Effect("overlap-response", "card", card, RuleTiming.FigureBeforeDisplacement,
            """{"type":"damage","amount":2}""") with
        {
            Source = new("card", card) { CommandResponse = "mover" },
            Conditions = new("hasTargets") { Target = target },
            Target = target
        };
        var room = await Create(http, token, [effect], package => package with
        {
            Cards = package.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { Massive = true } } : c).ToArray(),
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Massive = true, Figures = 1 },
                Enemy => unit with { Health = mode == "lethal" ? 2 : 8, Figures = 1,
                    Size = mode == "large" ? new(2, 1) : new(1, 1) },
                _ => unit
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var mover = mode == "deploy"
            ? (await red.Apply(new { type = "group.create", owner = "p1", unitDefId = Unit }, token)).Groups[^1]
            : await Place(red, "p1", 1, 1, token);
        var figureId = mover.FigureIds[0];
        var occupant = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        if (mode == "lethal")
            await Place(blue, "p2", 5, 1, token);
        var holder = mode == "opponent" ? blue : red;
        var hand = mode == "opponent" ? "p2-hand" : "p1-hand";
        await holder.Apply(new { type = "card.add", zoneId = hand, defId = card }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        if (mode != "deploy")
        {
            await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
            await red.Apply(new { type = "action.move" }, token);
        }
        var view = await red.Apply(new { type = "figure.move", figureId, x = 2, y = 1 }, token);
        if (mode is "play" or "skip" or "lethal")
        {
            Assert.Equal(["play", "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
            var hidden = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Null(hidden.Action.Choice!.Options);
            Assert.Null(hidden.Action.Choice.Prompt);
            view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
        }
        var played = mode is "play" or "lethal";
        if (mode != "lethal")
        {
            var push = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Equal("figure.massivePush", push.Action.Choice?.Kind);
            Assert.Equal(played ? 2 : 0, push.Figures.Single(f => f.Id == occupant).Damage);
            var done = await blue.Apply(Choose(push, push.Action.Choice!.Options![0].Id), token);
            view = await red.View(v => v.Seq == done.Seq, token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(2, view.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(mode == "lethal", view.Figures.Single(f => f.Id == occupant).Defeated);
        Assert.Equal(played ? 0 : 1, view.Zones.Single(z => z.Id == hand).Cards.Length);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == occupant).Damage);
        Assert.Equal(2, undone.Figures.Single(f => f.Id == occupant).X);
        Assert.Equal(mode == "deploy" ? (int?)null : 1, undone.Figures.Single(f => f.Id == figureId).X);
        Assert.Single(undone.Zones.Single(z => z.Id == hand).Cards);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyMassiveMoverCanPushIncapacitatedFigure(bool massive)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await Create(http, token,
        [
            Effect("training-hit", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"defeat","target":{"kind":"enemy"}}"""),
            Effect("stay-on-map", "unit", Enemy, RuleTiming.FigureBeforeDefeat,
                """{"type":"replaceDefeat","operations":[{"type":"incapacitate","allowedKinds":["move"]}]}""")
                with { Mode = "replacement" }
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Massive = massive } : unit).ToArray()
        });

        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var mover = await Place(red, "p1", 1, 1, token);
        var displaced = await Place(blue, "p2", 2, 1, token);
        var figureId = mover.FigureIds[0];
        var displacedId = displaced.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        var ready = await red.Apply(new { type = "action.move" }, token);
        Assert.True(ready.Figures.Single(figure => figure.Id == displacedId).IsIncapacitated);
        var move = new { type = "figure.move", figureId, x = 2, y = 1, path = new[] { new { x = 2, y = 1 } } };
        if (!massive)
        {
            Assert.Equal("落点有棋子，换个空位", (await red.Do(move, token)).Error);
            return;
        }

        var pending = await red.Apply(move, token);
        Assert.Null(pending.Action.Choice!.Options);
        Assert.Equal(1, pending.Figures.Single(figure => figure.Id == figureId).X);
        Assert.Equal(ready.Action.MovementPoints, pending.Action.MovementPoints);
        await using var reconnect = new TableSession(app, blue.PlayerId);
        var choosing = await reconnect.Connect(roomId, "蓝方", token);
        var choice = choosing.Action.Choice!;
        Assert.Equal("figure.massivePush", choice.Kind);
        Assert.All(choice.Options!, option =>
        {
            Assert.NotNull(option.Cell);
            Assert.Equal(1, Math.Max(Math.Abs(option.Cell!.Value.X - 2), Math.Abs(option.Cell.Value.Y - 1)));
        });
        var option = Assert.Single(choice.Options!, item => item.Cell is { X: 3, Y: 1 });
        var resolved = await reconnect.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = option.Id,
            seq = choosing.Seq, requestId = "push-destination"
        }, token);
        Assert.Equal(2, resolved.Figures.Single(figure => figure.Id == figureId).X);
        Assert.Equal(3, resolved.Figures.Single(figure => figure.Id == displacedId).X);
        Assert.Equal(0, resolved.Action.MovementPoints);
        Assert.Equal("推离棋子后，本次激活不能再移动",
            (await red.Do(new { type = "action.move" }, token)).Error);

        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, restored.Figures.Single(figure => figure.Id == figureId).X);
        Assert.Equal(2, restored.Figures.Single(figure => figure.Id == displacedId).X);
        Assert.Equal(ready.Action.MovementPoints, restored.Action.MovementPoints);
    }

    [Fact]
    public async Task HeroMarkersIncludeWithdrawnAndIncapacitatedHeroesWhenLastMarkerIsRemoved()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var grant = Effect("issue-badges", "scenario", "supplies", RuleTiming.RoundStart, """
            {"type":"forEachTarget","limit":4,"target":{"kind":"playerChoice","objectKind":"hero",
              "includeWithdrawn":true,"includeIncapacitated":true},
             "operations":[{"type":"changeMarker","markerId":"badge","delta":1,
               "target":{"kind":"context","selector":"iteration.target","objectKind":"hero",
                 "includeWithdrawn":true,"includeIncapacitated":true}}]}
            """) with
        {
            Timing = [RuleTiming.RoundStart, RuleTiming.FigureMarkerDiscarded],
            Conditions = new("markerCount")
            {
                MarkerId = "badge", Operator = "eq", Value = JsonSerializer.SerializeToElement(0),
                Target = new("playerChoice") { ObjectKind = "hero", IncludeWithdrawn = true, IncludeIncapacitated = true }
            }
        };
        var remove = Effect("remove-badge", "scenario", "supplies", RuleTiming.ActivationStart, """
            {"type":"changeMarker","markerId":"badge","delta":-1,
             "target":{"kind":"context","selector":"activation.figure","objectKind":"hero",
               "includeWithdrawn":true,"includeIncapacitated":true}}
            """);
        var package = demo with
        {
            Effects = [grant, remove],
            Units = demo.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var invalid = grant with { Conditions = grant.Conditions! with { Target = grant.Conditions.Target! with { Range = 2 } } };
        Assert.Contains("includeWithdrawn",
            Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(package with { Effects = [invalid] })).Message);

        var room = TestRoom(package) with { Mode = "campaign" };
        var ready = NoticeFigure("ready", "ready-group", "p2", Enemy, 1, 1);
        var down = NoticeFigure("down", "down-group", "p2", Enemy, 2, 1) with
        {
            Flags = new() { ["incapacitated"] = true }
        };
        var withdrawn = DamageEngine.RemoveFromMap(NoticeFigure("withdrawn", "withdrawn-group", "p2", Enemy, 3, 1)) with
        {
            Flags = new() { ["withdrawn"] = true, ["wounded"] = true }
        };
        var reserve = NoticeFigure("reserve", "reserve-group", "p2", Enemy, 0, 0) with { X = null, Y = null };
        room.Board.Figures.AddRange([ready, down, withdrawn, reserve]);
        foreach (var figure in room.Board.Figures)
            room.Board.Groups.Add(new(figure.GroupId, figure.Owner, figure.UnitDefId, figure.Label, false, [figure.Id]));

        Run(RuleTiming.RoundStart);
        Assert.Equal(new[] { 1, 1, 1, 0 }, Badges());
        Run(RuleTiming.ActivationStart, ready.Id);
        Assert.Equal(new[] { 0, 1, 1, 0 }, Badges());
        Run(RuleTiming.ActivationStart, down.Id);
        Assert.Equal(new[] { 0, 0, 1, 0 }, Badges());
        Run(RuleTiming.ActivationStart, withdrawn.Id);
        Assert.Equal(new[] { 1, 1, 1, 0 }, Badges());

        int[] Badges() => room.Board.Figures.Select(figure => InstanceMarkers.Count(figure.Markers, "badge")).ToArray();
        void Run(string timing, string? figureId = null)
        {
            var id = RoomState.NewId();
            var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new(id));
            EffectRuntime.Enqueue(rules, timing, id, new(Seat: "p2", FigureId: figureId));
            rules.Drain();
        }
    }

    [Fact]
    public async Task IncapacitatedFigureStaysOnMapAndItsNextActivationOnlyAllowsOneMove()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string room;
        string figureId;
        string groupId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            room = await Create(http, token,
            [
                Effect("training-hit", "unit", Unit, RuleTiming.ActivationStart, """
                    {"type":"sequence","operations":[
                      {"type":"applyCondition","conditionId":"stalled","target":{"kind":"enemy"}},
                      {"type":"defeat","target":{"kind":"enemy"}}
                    ]}
                    """),
                Effect("stay-on-map", "unit", Enemy, RuleTiming.FigureBeforeDefeat, """
                    {"type":"replaceDefeat","operations":[{"type":"incapacitate","allowedKinds":["move"]}]}
                    """) with { Mode = "replacement" }
            ]);
            await using var red = new TableSession(app);
            await using var blue = new TableSession(app, playerId);
            await red.Join(room, "红方", "p1", token);
            await blue.Join(room, "蓝方", "p2", token);
            var own = await Place(red, "p1", 1, 1, token);
            var opposing = await Place(blue, "p2", 2, 1, token);
            groupId = opposing.Id;
            figureId = opposing.FigureIds[0];

            var activate = new { type = "activation.start", groupId = own.Id };
            var started = await red.Apply(activate, token);
            var affected = started.Figures.Single(figure => figure.Id == figureId);
            Assert.True(affected.Flags["incapacitated"]);
            Assert.False(affected.Defeated);
            Assert.Equal(("p2", 2, 1), (affected.Owner, affected.X, affected.Y));
            Assert.Empty(affected.Conditions);

            var undone = await red.Apply(new { type = "undo" }, token);
            Assert.False(undone.Figures.Single(figure => figure.Id == figureId).Flags.ContainsKey("incapacitated"));
            await red.Apply(activate, token);
            await red.Apply(new { type = "activation.end" }, token);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        await restored.Connect(room, "蓝方", token);
        var limited = await restored.Apply(new { type = "activation.start", groupId }, token);
        Assert.Equal((0, 1), (limited.Action.ActionIndex, limited.Action.ActionsLeft));
        Assert.Equal(1, limited.Action.BaseActions);
        const string reason = "任务规则限制了这枚棋子可用的行动类型";
        Assert.Equal(reason, limited.Action.Available.Single(option => option.Type == "attack").Reason);
        Assert.Equal(reason, (await restored.Do(new { type = "attack.declare", attackerFigureId = figureId }, token)).Error);
        var moved = await restored.Apply(new { type = "action.move" }, token);
        Assert.Equal((1, 0), (moved.Action.ActionIndex, moved.Action.ActionsLeft));
        Assert.True(moved.Action.MovementPoints > 0);
    }

    [Fact]
    public async Task VoluntaryMovementPathCanRestrictAnActionForTheCurrentActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var restriction = Effect("limit-after-departure", "unit", Unit, RuleTiming.FigureLeaveSpace, """
            {"type":"setActivationActionAvailability","target":{"kind":"self"},"actions":["attack"],"available":false}
            """) with
        {
            NameZh = "移动后禁攻",
            Conditions = new("activationMovement") { State = "leftStartingSpace" }
        };
        var room = await Create(http, token, [restriction]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var figureId = group.FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        await red.Apply(new { type = "action.move" }, token);
        var moved = await red.Apply(new
        {
            type = "figure.move", figureId, x = 2, y = 1,
            path = new[] { new { x = 2, y = 1 } }
        }, token);
        var returned = await red.Apply(new
        {
            type = "figure.move", figureId, x = 1, y = 1,
            path = new[] { new { x = 1, y = 1 } }
        }, token);

        Assert.Equal((1, 1), (returned.Figures.Single(figure => figure.Id == figureId).X,
            returned.Figures.Single(figure => figure.Id == figureId).Y));
        Assert.Single(moved.Log, entry => entry.Text.Contains("移动后禁攻"));
        Assert.DoesNotContain(returned.Log, entry => entry.Seq == returned.Seq && entry.Text.Contains("移动后禁攻"));
        var attack = Assert.Single(returned.Action.Available, option => option.Type == "attack");
        Assert.False(attack.Enabled);
        Assert.Equal("本次激活不能执行该行动", attack.Reason);
        Assert.Equal(attack.Reason, (await red.Do(new { type = "attack.declare", attackerFigureId = figureId }, token)).Error);
    }

    [Fact]
    public async Task LeftoverMovementPointsAreNotOfferedOnceMovementIsBlocked()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        // 先拿到移动点，再禁止移动：点数还在，但不能再列出可走的格子。
        var room = await Create(http, token, [
            Effect("points-then-block", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"extraMovement","target":{"kind":"self"},"points":2}""",
                """{"type":"setActivationActionAvailability","target":{"kind":"self"},"actions":["move"],"available":false}""")
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var active = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        Assert.Equal(2, active.Action.MovementPoints);
        var move = Assert.Single(active.Action.Available, option => option.Type == "figure.move");
        Assert.False(move.Enabled);
        Assert.Equal("本次激活不能执行移动", move.Reason);
        Assert.Empty(move.CellOptions ?? []);
        Assert.Null(move.RotationOptions);
        Assert.Equal(move.Reason, (await red.Do(new
        {
            type = "figure.move", figureId = group.FigureIds[0], x = 2, y = 1,
            path = new[] { new { x = 2, y = 1 } }
        }, token)).Error);
    }

    [Fact]
    public async Task MissionLimitIgnoresPushAndOutsidePointsButAllowsOwnMovement()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ownActivation = new ConditionExpr("compare")
        {
            Ref = "source.figure", Operator = "eq", Value = JsonSerializer.SerializeToElement(new { @ref = "activation.figure" })
        };
        var room = await Create(http, token, [
            Effect("training-limits", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"setActivationLimits","target":{"kind":"enemy"},"limits":{"move":1},"allowedKinds":["move"],
                 "preventPush":true,"movementPointsOnlyDuringActivation":true}
                """,
                """{"type":"move","target":{"kind":"enemy"},"mode":"push","points":1,"destination":{"x":3,"y":1}}""",
                """{"type":"extraMovement","target":{"kind":"enemy"},"points":3}""",
                """{"type":"extraMovement","target":{"kind":"enemy"},"points":1,"immediateOutsideActivation":true}""",
                """{"type":"insertAction","target":{"kind":"enemy"},"actionKind":"move","points":1}""",
                """{"type":"insertAction","target":{"kind":"enemy"},"actionKind":"general","points":1}""",
                """{"type":"extraMovement","target":{"kind":"self"},"points":1}""") with { Conditions = ownActivation },
            Effect("training-grant", "unit", Enemy, RuleTiming.ActivationStart,
                """{"type":"extraMovement","target":{"kind":"self"},"points":2}""") with { Conditions = ownActivation }
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Massive = true } : unit).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var mover = await Place(red, "p1", 1, 1, token);
        var protectedGroup = await Place(blue, "p2", 2, 1, token);
        var figureId = protectedGroup.FigureIds[0];
        var ready = await red.Apply(new { type = "activation.start", groupId = mover.Id }, token);
        Assert.Null(ready.Action.Choice);
        Assert.Equal(2, ready.Figures.Single(item => item.Id == figureId).X);
        Assert.Equal(1, ready.Action.MovementPoints);
        await red.Apply(new { type = "action.move" }, token);
        var overlap = await red.Do(new { type = "figure.move", figureId = mover.FigureIds[0],
            x = 2, y = 1, path = new[] { new { x = 2, y = 1 } } }, token);
        Assert.Equal("落点有棋子，换个空位", overlap.Error);
        await red.Apply(new { type = "activation.end" }, token);
        var active = await blue.Apply(new { type = "activation.start", groupId = protectedGroup.Id }, token);
        Assert.Equal(2, active.Action.MovementPoints);
        var moved = await blue.Apply(new { type = "action.move" }, token);
        Assert.True(moved.Action.MovementPoints > 2);
        Assert.False(moved.Action.Available.Single(option => option.Type == "move").Enabled);
        var walked = await blue.Apply(new { type = "figure.move", figureId, x = 3, y = 1,
            path = new[] { new { x = 3, y = 1 } } }, token);
        Assert.Equal(3, walked.Figures.Single(item => item.Id == figureId).X);
        Assert.Equal(moved.Action.MovementPoints - 1, walked.Action.MovementPoints);
    }

    [Theory]
    [InlineData("push", 3)]
    [InlineData("voluntarySpaces", 3)]
    [InlineData("voluntary", 2)]
    public async Task MissionLimitDistinguishesPointsFromSpaces(string mode, int expectedX)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("point-limit", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"setActivationLimits","target":{"kind":"enemy"},"movementPointsOnlyDuringActivation":true}""",
                $$$"""
                {"type":"move","target":{"kind":"enemy"},"mode":"{{{mode}}}","points":1,"destination":{"x":3,"y":1}}
                """)
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var other = await Place(red, "p2", 2, 1, token);
        var active = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(expectedX, active.Figures.Single(item => item.Id == other.FigureIds[0]).X);
    }

    [Fact]
    public async Task MissionLimitRequiresMoveActionEvenDuringOwnActivation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("move-only", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"setActivationLimits","target":{"kind":"self"},"movementPointsOnlyFromMove":true}""",
                """{"type":"extraMovement","target":{"kind":"self"},"points":2}""",
                """{"type":"move","target":{"kind":"self"},"mode":"voluntary","points":1,"destination":{"x":2,"y":1}}""",
                """{"type":"insertAction","target":{"kind":"self"},"actionKind":"move","points":1}""")
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var active = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(1, active.Figures.Single(item => item.Id == group.FigureIds[0]).X);
        var choice = Assert.IsType<ChoiceView>(active.Action.Choice);
        Assert.Contains(choice.Options!, option => option.Id == "cell:2:1");
        var ready = await red.Apply(new { type = "choice.resolve", choiceId = choice.Id, optionId = "pass",
            requestId = Guid.NewGuid().ToString(), seq = active.Seq }, token);
        Assert.Equal(0, ready.Action.MovementPoints);
        var reason = ready.Action.Available.Single(option => option.Type == "action.strainMove").Reason;
        Assert.Equal("任务限制了移动点来源，不能用疲劳换移动点", reason);
        Assert.Equal(0, ready.Action.StrainMoveRemaining);
        Assert.Equal(reason, (await red.Do(new { type = "action.strainMove" }, token)).Error);
        var moved = await red.Apply(new { type = "action.move" }, token);
        Assert.True(moved.Action.MovementPoints > 0);
        var walked = await red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x = 2, y = 1 }, token);
        Assert.Equal(moved.Action.MovementPoints - 1, walked.Action.MovementPoints);
    }

    [Fact]
    public async Task MissionLimitCountsMoveActionsSeparatelyFromTheOrdinaryBudget()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
        [
            Effect("training-limit", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"setActivationLimits","target":{"kind":"self"},"limits":{"move":1}}
                """)
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var moved = await red.Apply(new { type = "action.move" }, token);
        Assert.Equal(1, moved.Action.ActionsLeft);
        const string reason = "本次激活中这种行动已达任务规定的次数上限";
        Assert.Equal(reason, moved.Action.Available.Single(option => option.Type == "move").Reason);
        Assert.Equal(reason, (await red.Do(new { type = "action.move" }, token)).Error);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.True(undone.Action.Available.Single(option => option.Type == "move").Enabled);
    }

    [Theory]
    [InlineData("setActivationLimits")]
    [InlineData("incapacitate")]
    public async Task ActionLimitsValidateEffectIdsAgainstTheWholePackage(string operation)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var signal = Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
            with { Mode = "activated", Cost = new("action", 1) };
        PackageDef WithLimits(string list) => demo with
        {
            Effects = [Effect("limit", "unit", Unit, RuleTiming.ActivationStart,
                $$"""{"type":"{{operation}}","target":{"kind":"self"},"allowedEffects":{{list}} }"""), signal]
        };

        PackageValidation.Validate(WithLimits("""["signal"]"""));
        PackageValidation.Validate(WithLimits("[]"));
        foreach (var invalid in new[] { """["missing"]""", """["signal",1]""", "42" })
        {
            var error = Assert.Throws<InvalidDataException>(() => PackageValidation.Validate(WithLimits(invalid)));
            Assert.Contains("allowedEffects", error.Message);
        }
    }

    [Fact]
    public async Task MissionLimitAllowsOnlyListedEffectsToSpendActions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string allowed = "signal-relay";
        const string blocked = "signal-flare";
        const string free = "signal-lamp";
        EffectDef Signal(string id, CostSpec? cost) => Effect(id, "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
            with { Mode = "activated", NameZh = id, Cost = cost };
        var room = await Create(http, token,
        [
            Effect("signal-limit", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"setActivationLimits","target":{"kind":"self"},"allowedKinds":[],"allowedEffects":["signal-relay"]}
                """),
            Signal(allowed, new("action", 2)),
            Signal(blocked, new("vp-p1") { Actions = 1 }),
            Signal(free, null)
        ]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var started = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var effects = started.Action.Available.Where(option => option.Type == "effect.activate").ToArray();
        Assert.Equal(new[] { allowed, free }, effects.Select(option => option.Label));
        Assert.False(started.Action.Available.Single(option => option.Type == "move").Enabled);
        Assert.False((await player.Do(new { type = "effect.activate", effectId = blocked }, token)).Ok);

        var use = new { type = "effect.activate", effectId = effects[0].Id };
        var result = await player.Apply(use, token);
        Assert.Equal(0, result.Action.ActionsLeft);
        Assert.Equal(1, result.Trackers.Single(tracker => tracker.Id == "vp-p1").Value);
        Assert.False((await player.Do(use, token)).Ok);

        var restored = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(2, restored.Action.ActionsLeft);
        Assert.Contains(restored.Action.Available, option => option.Id == effects[0].Id);
        Assert.False((await player.Do(new { type = "effect.activate", effectId = blocked }, token)).Ok);
    }

    [Fact]
    public async Task ActivationLimitCanGrantThreeActions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
        [
            Effect("three-actions", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"setActivationLimits","target":{"kind":"self"},"actions":3}
                """)
        ]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var started = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);

        Assert.Equal(3, started.Action.BaseActions);
        Assert.Equal(3, started.Action.ActionsLeft);
    }

    [Fact]
    public async Task FigureEffectsApplyAndUndoDamageDefeatAndConditions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
        [
            Effect("practice", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"damage","amount":1,"target":{"kind":"self"}},
                    {"type":"strain","amount":1,"target":{"kind":"self"}},
                    {"type":"recover","resource":"damage","amount":1,"target":{"kind":"self"}},
                    {"type":"applyCondition","conditionId":"stalled","target":{"kind":"self"}},
                    {"type":"removeCondition","conditionId":"stalled","target":{"kind":"self"}},
                    {"type":"applyCondition","conditionId":"stalled","duration":{"type":"activation"},"target":{"kind":"self"}},
                    {"type":"defeat","target":{"kind":"enemy","objectKind":"figure"}}
                ]}
                """) with { LogZh = "步兵完成演习" }
        ]);

        await using var player = new TableSession(app);
        await using var enemy = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await enemy.Join(room, "蓝方", "p2", token);
        var own = await Place(player, "p1", 1, 1, token);
        var opposing = await Place(enemy, "p2", 3, 1, token);
        var started = await player.Apply(new { type = "activation.start", groupId = own.Id }, token);
        var actor = started.Figures.Single(figure => figure.Id == own.FigureIds[0]);
        Assert.Equal(1, actor.Damage);
        Assert.Equal(new[] { "stalled" }, actor.Conditions);
        Assert.True(started.Figures.Single(figure => figure.Id == opposing.FigureIds[0]).Defeated);
        Assert.Contains(started.Log, entry => entry.Text.Contains("步兵完成演习"));

        var undone = await player.Apply(new { type = "undo" }, token);
        var restored = undone.Figures.Single(figure => figure.Id == actor.Id);
        Assert.Equal(0, restored.Damage);
        Assert.Empty(restored.Conditions);
        Assert.False(undone.Figures.Single(figure => figure.Id == opposing.FigureIds[0]).Defeated);

        await player.Apply(new { type = "activation.start", groupId = own.Id }, token);
        var ended = await player.Apply(new { type = "activation.end" }, token);
        Assert.Empty(ended.Figures.Single(figure => figure.Id == actor.Id).Conditions);
    }

    [Fact]
    public async Task EffectCanRemoveAllConditionsFromATargetFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token,
        [
            Effect("clear-conditions", "unit", Unit, RuleTiming.ActivationStart, """
                {"type":"sequence","operations":[
                    {"type":"applyCondition","conditionId":"stalled","duration":{"type":"activation"},"target":{"kind":"self"}},
                    {"type":"applyCondition","conditionId":"stunned","target":{"kind":"self"}},
                    {"type":"removeAllConditions","target":{"kind":"self"}}
                ]}
                """)
        ], package => package with
        {
            Conditions = [.. package.Conditions, new("stunned", "停下！", "#8866aa")]
        });

        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);

        var activated = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);

        Assert.Empty(activated.Figures.Single(figure => figure.Id == group.FigureIds[0]).Conditions);
        Assert.Contains(activated.Log, entry => entry.Text.Contains("获得「停下！」。"));
        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Figures.Single(figure => figure.Id == group.FigureIds[0]).Conditions);
    }

    [Theory]
    [InlineData("jammed")]
    [InlineData("skip")]
    public async Task RemovingAnOptionalConditionLetsTheTargetOwnerChoose(string selection)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var effect = Effect("field-repair", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"removeCondition","category":"harmful","chooser":"targetOwner","optional":true,
             "target":{"kind":"context","selector":"repair.target"}}
            """);
        var room = TestRoom(package with
        {
            Effects = [effect],
            Conditions =
            [
                .. package.Conditions,
                new("jammed", "卡滞", "#885566") { Category = "harmful" },
                new("steady", "稳固", "#558866") { Category = "beneficial" }
            ]
        });
        PackageValidation.Validate(room.Package);
        var actor = NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1);
        var target = NoticeFigure("target", "target-group", "p2", Enemy, 2, 1) with
        {
            Conditions = ["jammed", "steady"]
        };
        room.Board.Figures.AddRange([actor, target]);
        var batch = new RuleBatch("field-repair");
        var hooks = new RuleHooks();
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "field-repair",
            new(FigureId: actor.Id, Values: EffectRuntime.Fields(("repair.target", target.Id))));
        rules.Drain();

        var choice = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Equal("p2", choice.Seat);
        Assert.Equal(new[] { "卡滞", "跳过" }, choice.Options.Select(option => option.Label));
        var resumed = JsonSerializer.Deserialize<RuleBatch>(
            JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json), Database.Json)!;
        rules = new(room, room.Board, "p2", null, hooks, resumed);
        rules.Resolve(selection == "jammed" ? "jammed" : choice.Options[1].Id);
        rules.Drain();

        var expected = selection == "jammed" ? new[] { "steady" } : new[] { "jammed", "steady" };
        Assert.Equal(expected, FigureDamage.RequireFigure(room.Board, target.Id).Conditions);
    }

    [Fact]
    public async Task RemovingOneConditionCategoryKeepsOtherConditionsAndTheirExpiry()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var clear = Effect("clean-up", "unit", Unit, RuleTiming.ActivationStart,
            """
            {"type":"removeAllConditions","category":"harmful","target":{"kind":"self"}}
            """,
            """
            {"type":"distributePowerMarkers","amount":{"sum":[1,{"ref":"removedConditions.count"}]},
             "powerId":"power.damage","target":{"kind":"self"}}
            """);
        var room = TestRoom(demo with
        {
            Effects = [clear],
            Conditions =
            [
                .. demo.Conditions,
                new("jammed", "卡滞", "#885566") { Category = "harmful" },
                new("steady", "稳固", "#558866") { Category = "beneficial" }
            ]
        });
        PackageValidation.Validate(room.Package);
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1) with
        {
            Conditions = ["jammed", "steady", "stalled"]
        };
        room.Board.Figures.Add(actor);
        var applied = FigureDamage.Conditions(room.Board, actor);
        room.Board.Effects.TimedConditions.Add(new(actor.Id, applied[0].InstanceId, "round", "1"));
        room.Board.Effects.TimedConditions.Add(new(actor.Id, applied[1].InstanceId, "round", "1"));
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("conditions"));

        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, actor.Id, new(FigureId: actor.Id));
        rules.Drain();

        var current = FigureDamage.RequireFigure(room.Board, actor.Id);
        Assert.Equal(applied[1..], FigureDamage.Conditions(room.Board, current));
        Assert.Contains(rules.Logs, entry => entry.Text.Contains("移除 1 项有害状态。"));
        var granted = Assert.Single(current.Markers!);
        Assert.Equal("power.damage", granted.Id);
        Assert.Equal(2, granted.Count);
        Assert.Equal(applied[1].InstanceId, Assert.Single(room.Board.Effects.TimedConditions).InstanceId);
    }

    [Theory]
    [InlineData(false, "guard", true)]
    [InlineData(true, "guard", false)]
    [InlineData(false, "scout", false)]
    public async Task CardImmunityChecksRecipientAndRemainsWhileExhausted(bool forTask, string tag, bool protectedNow)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string defId = "p1-card-01";
        var ward = Effect("ward", "card", defId, RuleTiming.ConditionApplyCheck,
            """{"type":"blockCondition","category":"harmful"}""") with
        {
            Mode = "passive",
            Source = new("card", defId) { GrantTo = new("playerChoice") { ObjectKind = "figure", Tags = ["guard"] } }
        };
        var room = await Create(http, token, [ward], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Unit ? unit with { Notes = tag } : unit).ToArray(),
            Conditions = [.. package.Conditions,
                new("jammed", "卡滞", "#885566") { Category = "harmful" },
                new("steady", "稳固", "#558866") { Category = "beneficial" }]
        });
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var figureId = group.FigureIds[0];
        var added = await player.Apply(new { type = "card.add", zoneId = "p1-play", defId }, token);
        var cardId = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        await player.Apply(new { type = "card.exhaust", cardId, forTask }, token);
        var adjusted = await player.Apply(new
        {
            type = "figure.adjust", figureId, conditionsAdd = new[] { "jammed", "steady" }
        }, token);
        var conditions = adjusted.Figures.Single(f => f.Id == figureId).Conditions;
        Assert.Contains("steady", conditions);
        Assert.Equal(!protectedNow, conditions.Contains("jammed"));
        if (protectedNow)
        {
            await player.Apply(new { type = "card.move", cardId, toZoneId = "p1-discard" }, token);
            var changed = await player.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "jammed" } }, token);
            Assert.Contains("jammed", changed.Figures.Single(f => f.Id == figureId).Conditions);
        }
    }

    [Fact]
    public async Task ConditionCategoryImmunityFollowsCurrentFaceForEffectsAndAdjustments()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var ward = Effect("ward", "unit", Unit, RuleTiming.ConditionApplyCheck,
            """{"type":"blockCondition","category":"harmful"}""") with
        {
            Mode = "passive",
            Source = new("unit", Unit) { Face = "healthy" }
        };
        var room = await Create(http, token,
        [
            ward,
            Effect("start-drill", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"applyCondition","conditionId":"jammed","target":{"kind":"self"}}""",
                """{"type":"applyCondition","conditionId":"steady","target":{"kind":"self"}}""")
        ], package => package with
        {
            Conditions =
            [
                .. package.Conditions,
                new("jammed", "卡滞", "#885566") { Category = "harmful" },
                new("unbalanced", "失衡", "#886655") { Category = "harmful" },
                new("steady", "稳固", "#558866") { Category = "beneficial" }
            ]
        });

        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        var group = await Place(player, "p1", 1, 1, token);
        var figureId = group.FigureIds[0];
        var activated = await player.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal(["steady"], activated.Figures.Single(figure => figure.Id == figureId).Conditions);

        var manual = await player.Apply(new
        {
            type = "figure.adjust", figureId, conditionsAdd = new[] { "unbalanced", "stalled" }
        }, token);
        Assert.Equal(["steady", "stalled"], manual.Figures.Single(figure => figure.Id == figureId).Conditions);

        await player.Apply(new { type = "figure.adjust", figureId, flags = new { wounded = true } }, token);
        var wounded = await player.Apply(new
        {
            type = "figure.adjust", figureId, conditionsAdd = new[] { "unbalanced" }
        }, token);
        Assert.Contains("unbalanced", wounded.Figures.Single(figure => figure.Id == figureId).Conditions);
        await player.Apply(new { type = "undo" }, token);
        await player.Apply(new { type = "undo" }, token);
        var healthy = await player.Apply(new
        {
            type = "figure.adjust", figureId, conditionsAdd = new[] { "unbalanced" }
        }, token);
        Assert.DoesNotContain("unbalanced", healthy.Figures.Single(figure => figure.Id == figureId).Conditions);
    }

    [Fact]
    public async Task MarkerCanStillBeUsedAsTheNameOfATrackerCost()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("check", "scenario", "supplies", RuleTiming.AttackAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with { Cost = new("marker", 2) };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Trackers.Add(new("marker", "补给点", "p1", 3));

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "a1");
        rules.Drain();

        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "marker").Value);
        Assert.Equal(1, room.Board.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Fact]
    public async Task ChoiceIsReusedInAnotherWindowAfterRestoringBoardAndIsolatedByAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("signal", "scenario", "supplies", RuleTiming.AttackDeclare,
            """{"type":"if","condition":{"type":"compare","ref":"choice.signal","operator":"eq","value":"advance"},"then":[{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}]}""") with
        {
            Timing = [RuleTiming.AttackDeclare, RuleTiming.AttackAfter],
            Choices = [new("signal", "请选择信号", ["hold", "advance"])]
        };
        var room = TestRoom(package with { Effects = [effect] });
        var hooks = new RuleHooks();
        var batch = new RuleBatch("first");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackDeclare, "a1", new(AttackId: "a1"));
        rules.Drain();
        Assert.NotNull(batch.Choice);
        rules.Resolve("advance");
        Assert.Equal(1, room.Board.Trackers.Single().Value);

        var board = JsonSerializer.Deserialize<BoardState>(JsonSerializer.Serialize(room.Board, Database.Json), Database.Json)!;
        batch = new RuleBatch("second");
        rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "a1", new(AttackId: "a1"));
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(2, board.Trackers.Single().Value);

        EffectRuntime.Enqueue(rules, RuleTiming.AttackDeclare, "a2", new(AttackId: "a2"));
        rules.Drain();
        Assert.NotNull(batch.Choice);
    }

    [Theory]
    [InlineData("scout", true)]
    [InlineData("medic", false)]
    public async Task RoundChoiceSurvivesRestoringBoardAndOnlyAffectsFirstHeroActivation(
        string selectedHero, bool scoutStunned)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("watch-order", "unit", Unit, RuleTiming.RoundStart,
            """
            {"type":"if","condition":{"type":"compare","ref":"window.timing","operator":"eq","value":"round.start"},
             "then":[{"type":"choose","choiceId":"watched","source":{"kind":"playerChoice","objectKind":"hero"},
                      "required":true,"remember":"round","prompt":"选择监视目标"}]}
            """,
            """
            {"type":"if","condition":{"type":"all","all":[
                {"type":"compare","ref":"window.timing","operator":"eq","value":"activation.start"},
                {"type":"compare","ref":"activation.hero","operator":"eq","value":true}]},
             "then":[
                {"type":"markOnce","key":"first-hero","scope":"round","limit":1},
                {"type":"if","condition":{"type":"compare","ref":"activation.figure","operator":"eq",
                                        "value":{"ref":"choice.watched"}},
                 "then":[{"type":"applyCondition","conditionId":"stun",
                          "target":{"kind":"context","selector":"activation.figure"}}]}
             ]}
            """) with { Timing = [RuleTiming.RoundStart, RuleTiming.ActivationStart] };
        var package = demo with
        {
            Effects = [effect],
            Conditions = [.. demo.Conditions, new("stun", "眩晕", "#8866aa")]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package) with { Mode = "campaign" };
        var board = room.Board with { Story = new("practice", "supplies", 1) };
        var observer = NoticeFigure("observer", "watch", "p1", Unit, 0, 1);
        var scout = NoticeFigure("scout", "recon", "p2", Enemy, 1, 1);
        var medic = NoticeFigure("medic", "aid", "p2", Enemy, 2, 1);
        board.Figures.AddRange([observer, scout, medic]);
        board.Story!.HeroGroups.UnionWith([scout.GroupId, medic.GroupId]);

        ChooseHero(selectedHero);
        board = JsonSerializer.Deserialize<BoardState>(JsonSerializer.Serialize(board, Database.Json), Database.Json)!;
        Activate(observer);
        Activate(scout);
        Activate(medic);
        Assert.Equal(scoutStunned, IsStunned(scout));
        Assert.False(IsStunned(medic));

        board.Activation = null;
        board.Round++;
        ChooseHero(medic.Id);
        Activate(medic);
        Assert.True(IsStunned(medic));

        void ChooseHero(string heroId)
        {
            EffectRuntime.Expire(room, board);
            Assert.Empty(board.Effects.Choices);
            var batch = new RuleBatch($"round:{board.Round}");
            var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
            EffectRuntime.Enqueue(rules, RuleTiming.RoundStart, $"round:{board.Round}");
            rules.Drain();
            Assert.Equal("p1", batch.Choice?.Seat);
            Assert.Equal([medic.Id, scout.Id], batch.Choice!.Options!.Select(option => option.Id).Order());
            rules.Resolve(heroId);
        }

        void Activate(FigureView figure)
        {
            var key = $"activation:{board.Round}:{figure.Id}";
            board.Activation = new(figure.GroupId, figure.Owner, figure.Id, 2, []) { Id = key };
            EffectRuntime.Expire(room, board);
            var batch = new RuleBatch(key);
            var rules = new RuleBatchContext(room, board, figure.Owner, null, new RuleHooks(), batch);
            rules.Enqueue(RuleTiming.ActivationStart, key, JsonSerializer.SerializeToElement(new
            {
                figure.GroupId, figureId = figure.Id, seat = figure.Owner, firstFigure = true
            }, Database.Json));
            rules.Drain();
            Assert.Null(batch.Choice);
        }

        bool IsStunned(FigureView figure) => board.Figures.Single(item => item.Id == figure.Id).Conditions.Contains("stun");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnitBlastOutsideAttackDamagesNearbyFiguresAndResolvesObjectDefeat(bool retain)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("area-burst", "unit", Unit, RuleTiming.RoundEnd,
            """{"type":"blast","target":{"kind":"self"},"radius":1,"amount":1}""");
        var room = TestRoom(package with { Effects = [effect] });
        var attackRules = retain ? new ObjectAttackRules { RetainOnDefeat = true } : null;
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "actor-group", "p1", Unit, 5, 4),
            NoticeFigure("nearby", "nearby-group", "p2", Enemy, 4, 4)
        ]);
        room.Board.Tokens.Add(new("crate", "crate", "补给箱", null, 5, 5, true, null)
        {
            Health = 1,
            Damage = 0,
            AttackRules = attackRules
        });
        room.Board.DoorObjects.Add("v:6,4", new("v:6,4", 1, 0, false) { AttackRules = attackRules });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("round-end"));

        EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, "round-end", new(Seat: "p1", FigureId: "actor"));
        rules.Drain();

        Assert.True(room.Board.Figures.Single(item => item.Id == "nearby").Damage == 1,
            string.Join(" | ", rules.Logs.Select(item => item.Text)));
        Assert.Empty(room.Board.Rolls);
        Assert.Equal(3, rules.Logs.Count(item => item.Type == "attack.damage" && item.Text.Contains("点爆炸伤害")));
        if (retain)
        {
            Assert.True(Assert.Single(room.Board.Tokens).IsIncapacitated);
            var door = room.Board.DoorObjects["v:6,4"];
            Assert.True(door.IsIncapacitated);
            Assert.False(room.Board.Map.Edges.Single(item => item.Id == "v:6,4").Open);

            var next = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("next-round-end"));
            EffectRuntime.Enqueue(next, RuleTiming.RoundEnd, "round-end", new(Seat: "p1", FigureId: "actor"));
            next.Drain();
            Assert.Equal(2, room.Board.Figures.Single(item => item.Id == "nearby").Damage);
            Assert.Equal(1, Assert.Single(room.Board.Tokens).Damage);
            Assert.Equal(door, room.Board.DoorObjects["v:6,4"]);
            Assert.Single(next.Logs, item => item.Type == "attack.damage");
            return;
        }

        Assert.DoesNotContain(room.Board.Tokens, item => item.Id == "crate");
        Assert.DoesNotContain(room.Board.Map.Edges, item => item.Id == "v:6,4");
        Assert.Contains(rules.Logs, item => item.Text.Contains("摧毁标记物 补给箱"));
        Assert.Contains(rules.Logs, item => item.Type == "door.destroy");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AttackTargetAreaDamageUsesDeclaredCellEvenWhenAttackDoesNoDamage(bool hit, bool targetMoved)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("target-area", "unit", Unit, RuleTiming.AttackAfter,
            """{"type":"damageAroundAttackTarget","radius":1,"amount":1}""");
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "actor-group", "p1", Unit, 3, 2),
            NoticeFigure("target", "target-group", "p2", Enemy, targetMoved ? 1 : 5, targetMoved ? 1 : 4),
            NoticeFigure("nearby", "nearby-group", "p2", Enemy, 4, 4)
        ]);
        room.Board.Tokens.Add(new("crate", "crate", "补给箱", null, 5, 5, true, null)
        {
            Health = 1,
            Damage = 0
        });
        room.Board.DoorObjects.Add("v:6,4", new("v:6,4", 1, 0, false));
        room.Board.Rolls.Add(new("attack", 1, "p1", "attack", null, "actor", null, null, [],
            new(0, 0, 0, 0, 0, 0, 0, []), new(5, 0, 0, 0, 0, 0, 0, 5, hit), Applied: true)
        { Target = new("figure", "target"), DamageSuffered = 0 });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));

        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(Seat: "p1", FigureId: "actor",
            AttackId: "attack", Values: EffectRuntime.Fields(("attack.targetCell", new Cell(5, 4)))));
        rules.Drain();

        Assert.Equal(0, room.Board.Figures.Single(item => item.Id == "actor").Damage);
        Assert.Equal(hit && !targetMoved ? 1 : 0, room.Board.Figures.Single(item => item.Id == "target").Damage);
        Assert.Equal(hit ? 1 : 0, room.Board.Figures.Single(item => item.Id == "nearby").Damage);
        Assert.Equal(!hit, room.Board.Tokens.Any(item => item.Id == "crate"));
        Assert.Equal(!hit, room.Board.Map.Edges.Any(item => item.Id == "v:6,4"));
    }

    [Theory]
    [InlineData("nearby", false)]
    [InlineData("crate", true)]
    [InlineData("v:6,4", false)]
    [InlineData(null, true)]
    public async Task AttackAreaChoiceDamagesOnlyOneEligibleTarget(string? choice, bool moved)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        const string filter = """{"kind":"playerChoice","objectKind":"damageable","attackTargetRadius":1,"excludeRef":"attack.target"}""";
        var effect = Effect("one-target", "unit", Unit, RuleTiming.AttackAfter,
            """{"type":"damage","amount":1}""") with
        {
            Target = JsonSerializer.Deserialize<TargetSpec>(filter, Database.Json)
        };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "actor-group", "p1", Unit, 1, 1),
            NoticeFigure("target", "target-group", "p2", Enemy, moved ? 2 : 5, 4),
            NoticeFigure("nearby", "nearby-group", "p2", Enemy, 4, 4)
        ]);
        room.Board.Tokens.Add(new("crate", "crate", "补给箱", null, 5, 4, true, null) { Health = 1, Damage = 0 });
        room.Board.Tokens.Add(new("hidden", "hidden", "暗面", null, 5, 5, false, null) { Health = 1, Damage = 0 });
        room.Board.DoorObjects.Add("v:6,4", new("v:6,4", 1, 0, false));
        var batch = new RuleBatch("area");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(Seat: "p1", FigureId: "actor",
            AttackId: "attack", Values: EffectRuntime.Fields(("attack.target", "target"), ("attack.targetKind", "figure"),
                ("attack.hit", false), ("attack.targetCell", choice is null ? (Cell?)null : new Cell(5, 4)))));
        rules.Drain();

        if (choice is not null)
        {
            Assert.Equal(["crate", "nearby", "v:6,4"], Assert.IsType<PendingChoice>(batch.Choice).Options.Select(o => o.Id).Order());
            var saved = JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json);
            batch = JsonSerializer.Deserialize<RuleBatch>(saved, Database.Json)!;
            rules = new(room, room.Board, "p1", null, new RuleHooks(), batch);
            rules.Resolve(choice);
            rules.Drain();
        }
        Assert.Null(batch.Choice);
        Assert.All(room.Board.Figures, f => Assert.Equal(f.Id == choice ? 1 : 0, f.Damage));
        Assert.Equal(choice != "crate", room.Board.Tokens.Any(t => t.Id == "crate"));
        Assert.Contains(room.Board.Tokens, t => t.Id == "hidden");
        Assert.Equal(choice != "v:6,4", room.Board.Map.Edges.Any(edge => edge.Id == "v:6,4"));
    }

    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(true, 0, 1)]
    [InlineData(true, 2, 4)]
    public async Task HitAndAppliedDamageUseDistinctValues(bool hit, int actualDamage, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var onHit = Reward("hit", "scenario", "supplies", "p1", "命中") with
        {
            Timing = [RuleTiming.AttackAfter],
            Conditions = new("compare") { Ref = "attack.hit", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) }
        };
        var onDamage = Effect("damage", "scenario", "supplies", RuleTiming.AttackAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":3}""") with
        {
            Conditions = new("compare") { Ref = "attack.damage", Operator = "gt", Value = JsonSerializer.SerializeToElement(0) }
        };
        var room = TestRoom(package with { Effects = [onHit, onDamage] });
        room.Board.Rolls.Add(new("a1", 1, "p1", "attack", null, null, null, null, [],
            new(0, 0, 0, 0, 0, 0, 0, []), new(5, 0, 0, 0, 0, 0, 0, 5, hit), Applied: true));
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "a1", new(AttackId: "a1", Values: EffectRuntime.Fields(("attack.damage", actualDamage))));
        rules.Drain();
        Assert.Equal(expected, room.Board.Trackers.Single().Value);
    }

    [Fact]
    public async Task AttackContextExposesParticipantSeatsForGenericConditions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("ally-hit", "scenario", "supplies", RuleTiming.AttackAfter,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Conditions = new("compare")
            {
                Ref = "attack.target.owner", Operator = "eq",
                Value = JsonSerializer.SerializeToElement("p2")
            }
        };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Figures.AddRange([
            NoticeFigure("attacker", "attackers", "p1", Unit, 1, 1),
            NoticeFigure("defender", "defenders", "p2", Enemy, 2, 1)
        ]);
        room.Board.Rolls.Add(new("attack", 1, "p1", "attack", null, "attacker", null, null, [],
            new(0, 0, 0, 0, 0, 0, 0, []), new(5, 0, 0, 0, 0, 0, 0, 5, true), Applied: true)
        { Target = new("figure", "defender") });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(Seat: "p1", FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.target", "defender"), ("attack.targetKind", "figure"))));
        rules.Drain();

        Assert.Equal(1, room.Board.Trackers.Single().Value);
    }

    [Theory]
    [InlineData("activate", 1)]
    [InlineData("@skip", 0)]
    public async Task ActiveUnitEffectOffersAnAttackResponseToItsOwner(string response, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var effect = Effect("defender-response", "unit", Enemy, RuleTiming.AttackAfter,
            """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""") with
        {
            Mode = "activated",
            Hint = new("响应攻击")
        };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Trackers.Add(new("vp-p2", "胜利分", "p2", 0));
        room.Board.Figures.AddRange([
            NoticeFigure("attacker", "attackers", "p1", Unit, 1, 1),
            NoticeFigure("defender", "defenders", "p2", Enemy, 2, 1)
        ]);
        var batch = new RuleBatch("attack");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.AttackAfter, "attack", new(Seat: "p1", FigureId: "attacker", AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.target", "defender"), ("attack.targetKind", "figure"))));
        rules.Drain();

        Assert.Equal("p2", batch.Choice?.Seat);
        Assert.Contains(batch.Choice!.Options, option => option.Id == "activate");
        rules.Resolve(response);

        Assert.Equal(expected, room.Board.Trackers.Single(item => item.Id == "vp-p2").Value);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ActivationWindowIdentifiesHeroGroupAndItsActiveFigure(bool storyHero, bool groupHero)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package) with { Mode = "campaign" };
        room = room with { Board = room.Board with { Story = new("practice", "practice", 1) } };
        if (storyHero)
            room.Board.Story!.HeroGroups.Add("hero-group");
        if (groupHero)
            room.Board.Groups.Add(new("hero-group", "p2", Enemy, "演习英雄组", false, ["hero-figure"])
            { HeroId = "practice-hero" });
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("activation-context"));
        var trigger = new RuleTrigger(RuleTiming.ActivationStart, "hero-activation",
            JsonSerializer.SerializeToElement(new { seat = "p2", groupId = "hero-group", figureId = "hero-figure" }, Database.Json));

        var window = EffectRuntime.ReadWindow(rules, trigger);

        Assert.Equal("hero-group", window.Values!["activation.groupId"].GetString());
        Assert.Equal("p2", window.Values["activation.seat"].GetString());
        Assert.Equal("hero-figure", window.Values["activation.figure"].GetString());
        Assert.True(window.Values["activation.hero"].GetBoolean());
    }

    [Fact]
    public async Task OwnActivationStartOffersOnlyTheActingFigureAndUndoRestoresTheChoice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var response = Reward("start-practice", "unit", Unit, "p1", "训练得分") with
        {
            Mode = "activated",
            Conditions = new("compare")
            {
                Ref = "activation.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" })
            }
        };
        var room = await Create(http, token, [response]);
        await using var player = new TableSession(app);
        await player.Join(room, "红方", "p1", token);
        await Place(player, "p1", 1, 1, token);
        var acting = await Place(player, "p1", 2, 1, token);
        var start = new { type = "activation.start", groupId = acting.Id };

        var started = await player.Apply(start, token);
        Assert.Equal("effect", started.Action.Choice?.Kind);
        var used = await player.Apply(Choose(started, "activate"), token);
        Assert.Null(used.Action.Choice);
        Assert.Equal(1, used.Trackers.Single(item => item.Id == "vp-p1").Value);

        var undone = await player.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Trackers.Single(item => item.Id == "vp-p1").Value);
        var restarted = await player.Apply(start, token);
        Assert.Equal("effect", restarted.Action.Choice?.Kind);
        var skipped = await player.Apply(Choose(restarted, "@skip"), token);
        Assert.Null(skipped.Action.Choice);
        Assert.Equal(0, skipped.Trackers.Single(item => item.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public async Task UnitCanRespondAtEnemyActivationStartAndUseItsActivationTokenCount(int tokens, int expectedResponses)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var cancellationToken = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", cancellationToken))!;
        var responseOperation = """
            {"type":"insertAction","target":{"kind":"self"},"actionKind":"attack",
             "attackTarget":{"kind":"context","selector":"activation.figure"}}
            """;
        var once = Effect("response-once", "unit", Unit, RuleTiming.ActivationStart, responseOperation) with
        {
            Mode = "activated",
            Limits = new(PerRound: 1),
            Conditions = new("all")
            {
                All =
                [
                    new("compare")
                    {
                        Ref = "source.activationTokens", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(1)
                    },
                    new("compare")
                    {
                        Ref = "activation.seat", Operator = "neq",
                        Value = JsonSerializer.SerializeToElement(new { @ref = "source.seat" })
                    },
                    new("compare")
                    {
                        Ref = "activation.hero", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(false)
                    }
                ]
            },
            Hint = new("响应敌方激活")
        };
        var twice = once with
        {
            Id = "response-twice",
            Limits = new(PerRound: 2),
            Conditions = new("all")
            {
                All =
                [
                    new("compare")
                    {
                        Ref = "source.activationTokens", Operator = "gte",
                        Value = JsonSerializer.SerializeToElement(2)
                    },
                    new("compare")
                    {
                        Ref = "activation.seat", Operator = "neq",
                        Value = JsonSerializer.SerializeToElement(new { @ref = "source.seat" })
                    },
                    new("compare")
                    {
                        Ref = "activation.hero", Operator = "eq",
                        Value = JsonSerializer.SerializeToElement(false)
                    }
                ]
            }
        };
        var room = await Create(http, cancellationToken, [once, twice], package => package with
        {
            Units =
            [
                .. package.Units.Select(unit => unit.Id == Unit
                    ? unit with { Figures = 1, Strain = 4, Name = "演习英雄" }
                    : unit),
                package.Units.Single(unit => unit.Id == Unit) with
                {
                    Id = "p1-pass-unit", Figures = 1, Strain = null, Name = "演习支援兵"
                }
            ]
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", cancellationToken);
        await blue.Join(room, "蓝方", "p2", cancellationToken);
        var sourceGroup = await Place(red, "p1", 1, 1, cancellationToken);
        await red.Apply(new { type = "group.setActivationTokens", groupId = sourceGroup.Id, tokens }, cancellationToken);
        var passGroupView = await red.Apply(new
        {
            type = "group.create", unitDefId = "p1-pass-unit", owner = "p1"
        }, cancellationToken);
        var passGroup = passGroupView.Groups[^1];
        await red.Apply(new { type = "figure.move", figureId = passGroup.FigureIds[0], x = 1, y = 3 }, cancellationToken);
        var enemyGroups = new[]
        {
            await Place(blue, "p2", 3, 1, cancellationToken),
            await Place(blue, "p2", 3, 2, cancellationToken)
        };

        var ownActivation = await red.Apply(new { type = "activation.start", groupId = passGroup.Id }, cancellationToken);
        Assert.Null(ownActivation.Action.Choice);
        await red.Apply(new { type = "activation.end" }, cancellationToken);

        for (var index = 0; index < enemyGroups.Length; index++)
        {
            var started = await blue.Apply(new { type = "activation.start", groupId = enemyGroups[index].Id }, cancellationToken);
            var view = await red.View(update => update.Seq == started.Seq, cancellationToken);
            var shouldRespond = index < expectedResponses;
            Assert.True((shouldRespond ? "effect" : null) == view.Action.Choice?.Kind,
                $"p1 choice={view.Action.Choice?.Kind}, p1 options={view.Action.Choice?.Options?.Length}, " +
                $"p2 choice={started.Action.Choice?.Kind}, p2 options={started.Action.Choice?.Options?.Length}");
            if (shouldRespond)
            {
                Assert.NotNull(view.Action.Choice!.Options);
                var response = await red.Apply(Choose(view, "activate"), cancellationToken);
                Assert.Equal("action.inserted", response.Action.Choice?.Kind);
                Assert.Contains(response.Action.Choice!.Options!, option => option.Id == "attack");
                await red.Apply(Choose(response, "pass"), cancellationToken);
            }
            if (index == 0)
            {
                await blue.Apply(new { type = "activation.end" }, cancellationToken);
                await red.Apply(new { type = "activation.start", groupId = sourceGroup.Id }, cancellationToken);
                await red.Apply(new { type = "activation.end" }, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task ActivationResponseLimitCanFollowSourceActivationTokens()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var response = Effect("response-token-limit", "unit", Unit, RuleTiming.ActivationStart,
            """{"type":"extraMovement","target":{"kind":"self"},"points":1}""") with
        {
            Mode = "activated",
            Limits = new() { PerRoundByActivationTokens = true },
            Hint = new("响应敌方激活")
        };
        PackageValidation.Validate(package with { Effects = [response] });
        Assert.True(response.Limits.PerRoundByActivationTokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADrawnCardCanReturnItselfAndDrawAgainInTheSameBatch(bool hasReplacement)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var replacement = Effect("replace-supply", "card", "p1-card-01", RuleTiming.CardDraw,
            """{"type":"sequence","operations":[{"type":"returnCard","card":"source.card","position":"bottom"},{"type":"draw","deck":"card.deck","count":1,"visibility":"owner"}]}""") with { LogZh = "换抽补给" };
        var room = await Create(http, token, [replacement]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var before = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        if (hasReplacement)
            before = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02" }, token);

        var drawn = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        Assert.Equal(hasReplacement ? "p1-card-02" : "p1-card-01",
            Assert.Single(drawn.Zones.Single(zone => zone.Id == "p1-hand").Cards).DefId);
        Assert.Equal(hasReplacement ? 1 : 0, drawn.Zones.Single(zone => zone.Id == "p1-deck").Count);
        Assert.Single(drawn.Log, entry => entry.Seq == drawn.Seq && entry.Text.Contains("换抽补给"));
        var opponent = await blue.View(view => view.Seq == drawn.Seq, token);
        Assert.DoesNotContain(opponent.Log, entry => entry.Text.Contains("换抽补给"));

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Equal(before.Zones.Single(zone => zone.Id == "p1-deck").Count, undone.Zones.Single(zone => zone.Id == "p1-deck").Count);
    }

    [Fact]
    public async Task SearchDeckLetsItsOwnerChooseAndTakeOneOfTheTopCards()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var search = Effect("search-practice-deck", "card", "p1-card-01", RuleTiming.CardDraw,
            """{"type":"searchDeck","deck":"p1-deck","count":2,"destination":"p1-hand","chooser":"owner"}""");
        var room = await Create(http, token, [search]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);

        var view = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        view = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02" }, token);
        view = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-03" }, token);
        view = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);

        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal(2, choice.Options!.Length);
        var hidden = await blue.View(item => item.Seq == view.Seq, token);
        Assert.Null(hidden.Action.Choice!.Options);
        var selectedId = choice.Options[0].Id;
        var resolved = await red.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = selectedId,
            seq = view.Seq, requestId = Guid.NewGuid()
        }, token);

        Assert.Null(resolved.Action.Choice);
        Assert.Contains(resolved.Zones.Single(zone => zone.Id == "p1-hand").Cards, card => card.Id == selectedId);
        Assert.Equal(1, resolved.Zones.Single(zone => zone.Id == "p1-deck").Count);
        var opponent = await blue.View(item => item.Seq == resolved.Seq, token);
        Assert.DoesNotContain(opponent.Zones.Single(zone => zone.Id == "p1-hand").Cards,
            card => card.Id == selectedId);

        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undone.Zones.Single(zone => zone.Id == "p1-hand").Cards);
        Assert.Equal(3, undone.Zones.Single(zone => zone.Id == "p1-deck").Count);
    }

    [Fact]
    public async Task SearchDeckCanFilterDefinitionsAndReturnUnselectedCardsToBottom()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var search = Effect("search-filter", "card", "p1-card-01", RuleTiming.CardDraw,
            """{"type":"searchDeck","deck":"p1-deck","count":2,"destination":"p1-hand","returnUnselected":"bottom","cardDefIds":["p1-card-02","p1-card-03"]}""");
        var room = await Create(http, token, [search]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);

        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02" }, token);
        var view = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-03" }, token);
        view = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);

        var choice = Assert.IsType<ChoiceView>(view.Action.Choice);
        Assert.Equal(2, choice.Options!.Length);
        var selected = choice.Options[0].Id;
        var resolved = await red.Apply(new
        {
            type = "choice.resolve", choiceId = choice.Id, optionId = selected,
            seq = view.Seq, requestId = Guid.NewGuid()
        }, token);

        Assert.Contains(resolved.Zones.Single(zone => zone.Id == "p1-hand").Cards, card => card.Id == selected);
        Assert.Single(resolved.Zones.Single(zone => zone.Id == "p1-deck").Cards);
        Assert.DoesNotContain(resolved.Zones.Single(zone => zone.Id == "p1-deck").Cards, card => card.Id == selected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PeekDeckLetsItsOwnerPutTheTopCardOnTheBottom(bool reveal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var peek = Effect("peek-deck", "card", "p1-card-01", RuleTiming.CardDraw,
            reveal ? """{"type":"peekDeck","deck":"p1-deck","chooser":"owner","reveal":true}"""
                : """{"type":"peekDeck","deck":"p1-deck","chooser":"owner"}""");
        var room = await Create(http, token, [peek]);
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);

        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-01" }, token);
        var view = await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02" }, token);
        view = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        var first = Assert.IsType<ChoiceView>(view.Action.Choice);
        var message = $"展示牌堆顶牌「{Assert.Single(first.Options!).Label}」。";
        var other = await blue.View(table => table.Seq == view.Seq, token);
        Assert.Null(other.Action.Choice?.Options);
        Assert.Equal(reveal, other.Log.Any(entry => entry.Text == message));
        var afterCard = await red.Apply(new
        {
            type = "choice.resolve", choiceId = first.Id, optionId = first.Options![0].Id,
            seq = view.Seq, requestId = Guid.NewGuid()
        }, token);
        var position = Assert.IsType<ChoiceView>(afterCard.Action.Choice);
        var resolved = await red.Apply(new
        {
            type = "choice.resolve", choiceId = position.Id, optionId = "bottom",
            seq = afterCard.Seq, requestId = Guid.NewGuid()
        }, token);

        other = await blue.View(table => table.Seq == resolved.Seq, token);
        Assert.Equal(reveal ? 1 : 0, other.Log.Count(entry => entry.Text == message));
        resolved = await red.Apply(new { type = "card.draw", fromZoneId = "p1-deck", toZoneId = "p1-hand", count = 1 }, token);
        Assert.Contains(resolved.Zones.Single(zone => zone.Id == "p1-hand").Cards, card => card.DefId == "p1-card-02");
    }

    [Theory]
    [InlineData(RuleTiming.AttackDeclare, false, "figure")]
    [InlineData(RuleTiming.DefenseResolve, true, "figure")]
    [InlineData(RuleTiming.AttackAfter, false, "token")]
    public async Task ManualAttackNoticesMatchParticipantsAndCurrentFace(string timing, bool wounded, string targetKind)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        EffectDef Notice(string id, string unit, string label) =>
            new(id, 1, new("unit", unit), "triggered", [timing], [])
            { Fallback = "manual", TextZh = label };
        var room = TestRoom(package with
        {
            Effects = [
                Notice("draft-1-" + Unit, Unit, "健康面"),
                Notice("draft-2-" + Unit + "-wounded", Unit, "负伤面"),
                Notice("explicit", Unit, "指定负伤面") with { Source = new("unit", Unit) { Face = "wounded" } },
                Notice("defender", Enemy, "防守效果") with { Mode = "activated" },
                Notice("adjacent", "p1-unit-2", "相邻友军") with
                {
                    Source = new("unit", "p1-unit-2")
                    {
                        AttackScope = new("adjacent") { Relation = "ally", ObjectKind = "figure" }
                    }
                },
                Notice("any", "p2-unit-2", "任意单位攻击") with
                {
                    Source = new("unit", "p2-unit-2") { AttackScope = new("attacker") }
                }
            ]
        });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "same-group", "p1", Unit, 1, 1) with { Flags = new() { ["wounded"] = wounded } },
            NoticeFigure("group-mate", "same-group", "p1", Unit, 0, 1),
            NoticeFigure("other-group", "other-group", "p1", Unit, 0, 2),
            NoticeFigure("target", "defenders", "p2", Enemy, 2, 1),
            NoticeFigure("other-hero", "other-hero", "p2", Enemy, 2, 2),
            NoticeFigure("adjacent", "near", "p1", "p1-unit-2", 1, 0),
            NoticeFigure("distant", "far", "p1", "p1-unit-2", 4, 0),
            NoticeFigure("observer", "observer", "p2", "p2-unit-2", 4, 1)
        ]);

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("attack"));
        rules.Enqueue(timing, "attack", JsonSerializer.SerializeToElement(new
        {
            rollId = "attack", attackerFigureId = "actor", target = new { kind = targetKind, id = "target" }, seat = "p1"
        }));
        rules.Drain();

        var expected = (wounded ? new[] { "负伤面", "指定负伤面" } : ["健康面"]).Append("相邻友军");
        Assert.Equal(expected.Select(label => "需手动处理：" + label),
            room.Board.Effects.Notices.Where(notice => notice.Seat == "p1").Select(notice => notice.Text));
        Assert.Equal(targetKind == "figure" ? ["需手动处理：防守效果", "需手动处理：任意单位攻击"] : ["需手动处理：任意单位攻击"],
            room.Board.Effects.Notices.Where(notice => notice.Seat == "p2").Select(notice => notice.Text));
        Assert.Equal(room.Board.Effects.Notices.Select(notice => (notice.Text, (string?)notice.Seat)),
            rules.Logs.Select(log => (log.Text, log.Audience)));
        Assert.False(rules.IsPaused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CardEffectImmunityFiltersRecipientsWithoutDisablingTheHolder(bool wounded)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string cardId = "practice-repair";
        var effect = Effect("practice-repair-effect", "card", cardId, RuleTiming.RestAfter,
            """
            {"type":"choose","choiceId":"recipient","required":true,"prompt":"选择维修对象",
             "source":{"kind":"ally","objectKind":"figure","includeSelf":true,"respectCardEffectImmunity":true}}
            """,
            """
            {"type":"recover","resource":"damage","amount":2,
             "target":{"kind":"context","selector":"choice.recipient","respectCardEffectImmunity":true}}
            """);
        var package = demo with
        {
            Cards = [.. demo.Cards, new(cardId, "维修套件", "补给", 0, null, null, "p2")],
            Units = demo.Units.Select(unit => unit.Id == Enemy ? unit with { ImmuneToCardEffects = [cardId] } : unit).ToArray(),
            Effects = [effect]
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package);
        var holder = NoticeFigure("holder", "holder-group", "p2", Enemy, 1, 1) with { Flags = new() { ["wounded"] = wounded }, Damage = 3 };
        var ally = NoticeFigure("ally", "ally-group", "p2", Unit, 1, 2) with { Damage = 3 };
        room.Board.Figures.AddRange([holder, ally]);
        room.Board.Groups.AddRange([
            new(holder.GroupId, "p2", Enemy, "维修员", false, [holder.Id]) { HeroId = "repairer" },
            new(ally.GroupId, "p2", Unit, "侦察员", false, [ally.Id])
        ]);
        var card = new CardView("repair-instance", cardId, true, false) { HeroId = "repairer" };
        room.Board.Zones.Add(new("p2-hero-repairer", "p2", "play", "英雄牌区", "all", [card]));
        var batch = new RuleBatch("repair");
        var hooks = new RuleHooks();
        var rules = new RuleBatchContext(room, room.Board, "p2", null, hooks, batch);
        var window = new EffectWindow("p2", holder.Id, Values: []);
        var trigger = new RuleTrigger(RuleTiming.RestAfter, "repair", JsonSerializer.SerializeToElement(window, Database.Json), "p2");
        var source = Assert.Single(EffectRuntime.Discover(rules, trigger));
        Assert.Equal(holder.Id, source.FigureId);

        var execution = new EffectExecution(rules, new(source, trigger, window));
        var self = new ConditionExpr("hasTargets") { Target = new("self") { RespectCardEffectImmunity = true } };
        Assert.False(execution.Matches(self));
        Assert.True(execution.Matches(self with { Target = new("self") }));

        EffectRuntime.Run(rules, new(source.Id, trigger));

        Assert.Equal(ally.Id, Assert.Single(batch.Choice!.Options).Id);
        rules.Resolve(ally.Id);

        Assert.Null(batch.Choice);
        Assert.Equal(3, room.Board.Figures.Single(figure => figure.Id == holder.Id).Damage);
        Assert.Equal(1, room.Board.Figures.Single(figure => figure.Id == ally.Id).Damage);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task ManualNoticeCanIgnoreExhaustionButNotTaskDepletion(bool allowExhausted, bool forTask, bool visible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string defId = "p1-card-01";
        var room = await Create(http, token, [
            new("check-card", 1, new("card", defId) { AllowExhausted = allowExhausted },
                "triggered", [RuleTiming.ActivationStart], [])
                { Fallback = "manual", TextZh = "核对补给数量" }
        ]);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(red, "p1", 1, 1, token);
        var added = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId }, token);
        var cardId = Assert.Single(added.Zones.Single(zone => zone.Id == "p1-play").Cards).Id;
        await red.Apply(new { type = "card.exhaust", cardId, forTask }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = group.Id }, token);
        if (visible)
            Assert.Equal("需手动处理：核对补给数量", Assert.Single(view.Action.Notices).Text);
        else
            Assert.Empty(view.Action.Notices);
        var other = await blue.View(item => item.Seq == view.Seq, token);
        Assert.Empty(other.Action.Notices);
        Assert.DoesNotContain(other.Log, entry => entry.Text.Contains("核对补给数量"));
    }

    [Fact]
    public async Task ManualCardNoticesRequireTheHoldersPlayZoneAndAReadyCard()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        const string cardDefId = "p1-card-01";
        var effect = new EffectDef("card-notice", 1, new("card", cardDefId), "triggered", [RuleTiming.AttackRoll], [])
        { Fallback = "manual", TextZh = "检查补给牌" };
        var room = TestRoom(package with { Effects = [effect] });
        room.Board.Groups.AddRange([
            new("hero-group", "p2", Enemy, "演习员", false, ["actor"]) { HeroId = "hero" },
            new("other-hero-group", "p2", Enemy, "观察员", false, ["other"]) { HeroId = "other" }
        ]);
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "hero-group", "p2", Enemy, 2, 1),
            NoticeFigure("other", "other-hero-group", "p2", Enemy, 2, 2),
            NoticeFigure("target", "guards", "p1", Unit, 1, 1)
        ]);
        room.Board.Zones.AddRange([
            new("p2-hero-hero", "p2", "play", "英雄牌区", "all", [
                Card("ready"), Card("task"), Card("exhausted") with { Exhausted = true },
                Card("disabled") with { Disabled = true }, Card("hidden") with { FaceUp = false },
                Card("wrong-hero") with { HeroId = "other" }, Card("wrong-seat") with { SecretOwner = "p1" }
            ]),
            new("p2-hero-other", "p2", "play", "观察员牌区", "all", [Card("other-hero")]),
            new("disabled", "p2", "play", "停用牌区", "all", [Card("in-disabled-zone")]) { Disabled = true },
            new("p2-hand", "p2", "hand", "手牌", "owner", [Card("in-hand")]),
            new("p2-discard", "p2", "discard", "弃牌堆", "all", [Card("discarded")])
        ]);
        room.Board.Interaction.ExhaustedCardIds.Add("task");

        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackRoll, "attack", new(FigureId: "actor", AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.target", "target"), ("attack.targetKind", "figure"))));
        rules.Drain();

        var notice = Assert.Single(room.Board.Effects.Notices);
        Assert.Equal(("p2", "需手动处理：检查补给牌"), (notice.Seat, notice.Text));
        Assert.Single(rules.Logs);
        Assert.False(rules.IsPaused);

        static CardView Card(string id) => new(id, cardDefId, true, false);
    }

    [Fact]
    public async Task CarriedWeaponSurgesExcludeTheUsedWeaponAndUnselectedDefinitions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", timeout.Token))!;
        var source = package.Units.First(unit => unit.Id == Enemy);
        var talent = package.Cards[0] with { Id = "test-talent" };
        var attackDie = package.Dice.First(die => die.Pool == "attack").Id;
        var effect = new EffectDef("collect-carried-surges", 1, new("card", talent.Id), "triggered",
            [RuleTiming.AttackBeforeSurges], [new EffectOp("addSurgesFromCarriedWeapons")
            {
                Arguments = new() { ["cardDefIds"] = JsonSerializer.SerializeToElement(new[] { "test-pistol" }) }
            }])
        { TextZh = "收集携带武器能力" };
        var pistol = new CardDef("test-pistol", "测试武器", "item", 1, null, null, null)
        {
            ItemCategory = "weapon",
            Weapon = new(new("ranged", [attackDie]), [new(1, 2, 0, "额外伤害")])
        };
        var otherItem = pistol with { Id = "test-other-item" };
        package = package with { Effects = [effect], Cards = [.. package.Cards, talent, pistol, otherItem] };
        PackageValidation.Validate(package);
        var baseRoom = TestRoom(package) with { Mode = "campaign" };
        var room = baseRoom with { Board = baseRoom.Board with
        {
            Story = new StoryState("book", "mission", 1)
            { HeroGroups = ["hero-group"], HeroIdsByGroup = new() { ["hero-group"] = "hero" } }
        } };
        room.Board.Groups.Add(new("hero-group", "p2", source.Id, "测试英雄", false, ["actor"])
            { HeroId = "hero" });
        room.Board.Figures.Add(NoticeFigure("actor", "hero-group", "p2", source.Id, 2, 1));
        room.Board.Zones.Add(new("p2-hero-hero", "p2", "play", "英雄牌区", "all", [
            new CardView("talent", talent.Id, true, false),
            Card("selected", "test-pistol", "owned-selected"),
            Card("other-pistol", "test-pistol", "owned-other"),
            Card("other-weapon", "test-other-item", "owned-other-weapon"),
            Card("hidden-pistol", "test-pistol", "owned-hidden") with { FaceUp = false },
            Card("disabled-pistol", "test-pistol", "owned-disabled") with { Disabled = true }
        ]));

        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new("attack"));
        var sourceEffect = new ActiveEffect(effect.Id, RuleHookScope.P2, 0, effect, "演习效果", "p2", "actor", "talent");
        var state = new EffectContinuation(sourceEffect,
            new(RuleTiming.AttackBeforeSurges, "attack", null, "p2"),
            new("p2", FigureId: "actor", AttackId: "attack", Values: EffectRuntime.Fields(
                ("attack.attacker", "actor"), ("attack.weaponCardId", "selected"))));
        state.Steps.Add(new(effect.Operations[0], null));
        new EffectExecution(rules, state).Continue();

        var output = Assert.Single(rules.EffectOutputs);
        Assert.Equal("addSurge", output.Type);
        var surge = output.Arguments["ability"].Deserialize<SurgeDef>(Database.Json)!;
        Assert.Equal((1, 2, 0), (surge.Cost, surge.Damage, surge.Pierce));

        var nonCampaignRoom = room with { Mode = "standard" };
        var nonCampaignRules = new RuleBatchContext(nonCampaignRoom, nonCampaignRoom.Board, "p2", null,
            new RuleHooks(), new("attack"));
        var nonCampaignState = new EffectContinuation(sourceEffect,
            new(RuleTiming.AttackBeforeSurges, "attack", null, "p2"),
            new("p2", FigureId: "actor", AttackId: "attack", Values: EffectRuntime.Fields(
                ("attack.attacker", "actor"), ("attack.weaponCardId", "selected"))));
        nonCampaignState.Steps.Add(new(effect.Operations[0], null));
        new EffectExecution(nonCampaignRules, nonCampaignState).Continue();
        Assert.Empty(nonCampaignRules.EffectOutputs);

        static CardView Card(string id, string defId, string ownedId) =>
            new(id, defId, true, false) { OwnedCardId = ownedId };
    }

    [Theory]
    [InlineData("actor", "target", "other-weapon", "melee", 1)]
    [InlineData("actor", "target", "other-weapon", "ranged", 0)]
    [InlineData("actor", "target", "ready", "melee", 3)]
    [InlineData("target", "actor", "other-weapon", "melee", 0)]
    public async Task WeaponAbilityCanFollowItsHolderAcrossWeapons(
        string attacker, string target, string weaponCardId, string weaponType, int expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string weaponId = "test-weapon";
        var weapon = package.Cards[0] with
        {
            Id = weaponId, ItemCategory = "weapon",
            Weapon = new CardWeaponDef(new AttackDef("melee", ["strike"]))
        };
        var ordinary = Effect("weapon-only", "card", weaponId, RuleTiming.AttackRoll,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""");
        var shared = Effect("holder-attack", "card", weaponId, RuleTiming.AttackRoll,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Source = ordinary.Source with { WeaponScope = "holderAttack" },
            Conditions = new("compare")
            {
                Ref = "attack.weaponType", Operator = "eq", Value = JsonSerializer.SerializeToElement("melee")
            }
        };
        package = package with { Cards = [.. package.Cards, weapon], Effects = [ordinary, shared] };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        room.Board.Groups.Add(new("hero-group", "p2", Enemy, "演习员", false, ["actor"]) { HeroId = "hero" });
        room.Board.Figures.AddRange([
            NoticeFigure("actor", "hero-group", "p2", Enemy, 2, 1),
            NoticeFigure("target", "guards", "p1", Unit, 1, 1)
        ]);
        room.Board.Zones.Add(new("p2-hero-hero", "p2", "play", "英雄牌区", "all", [
            new CardView("ready", weaponId, true, false),
            new CardView("exhausted", weaponId, true, true),
            new CardView("face-down", weaponId, false, false)
        ]));

        var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new("attack"));
        EffectRuntime.Enqueue(rules, RuleTiming.AttackRoll, "attack", new(FigureId: attacker, AttackId: "attack",
            Values: EffectRuntime.Fields(("attack.attacker", attacker), ("attack.target", target),
                ("attack.targetKind", "figure"), ("attack.weaponCardId", weaponCardId), ("attack.weaponType", weaponType))));
        rules.Drain();

        Assert.Equal(expected, Assert.Single(rules.Board.Trackers).Value);
    }

    [Fact]
    public async Task CardAttackScopesCanCoverItsHolderAndBoundCompanion()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string cardId = "test-talent";
        const string companionId = "practice-drone";
        var talent = package.Cards[0] with { Id = cardId };
        var companion = package.Units.Single(unit => unit.Id == Enemy) with
        {
            Id = companionId,
            Name = "练习无人机",
            NameZh = "练习无人机"
        };
        var attackDice = package.Dice.Where(die => die.Pool == "attack").Take(2).ToArray();
        var effect = Effect("holder-and-companion-attack-dice", "card", cardId, RuleTiming.AttackDicePool,
            JsonSerializer.Serialize(new
            {
                type = "replaceDie",
                pool = "attack",
                from = attackDice[0].Id,
                to = attackDice[1].Id
            })) with
        {
            Source = new("card", cardId)
            {
                AttackScopes =
                [
                    new("self"),
                    new("context") { Selector = $"source.companion.{companionId}" }
                ]
            }
        };
        package = package with { Cards = [.. package.Cards, talent], Units = [.. package.Units, companion], Effects = [effect] };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        room.Board.Groups.Add(new("holder-group", "p2", Enemy, "演习英雄组", false, ["holder"])
        {
            HeroId = "holder-hero"
        });
        room.Board.Groups.Add(new("companion-group", "p2", companionId, "练习同伴组", false, ["companion"])
        {
            CompanionOfFigureId = "holder"
        });
        room.Board.Groups.Add(new("ally-group", "p2", Enemy, "友方组", false, ["ally"]));
        room.Board.Groups.Add(new("enemy-group", "p1", Unit, "对方组", false, ["enemy"]));
        room.Board.Figures.AddRange([
            NoticeFigure("holder", "holder-group", "p2", Enemy, 1, 1),
            NoticeFigure("companion", "companion-group", "p2", companionId, 2, 1),
            NoticeFigure("ally", "ally-group", "p2", Enemy, 3, 1),
            NoticeFigure("enemy", "enemy-group", "p1", Unit, 4, 1)
        ]);
        room.Board.Zones.Add(new("p2-hero-holder-hero", "p2", "play", "英雄牌区", "all",
            [new CardView("talent-instance", cardId, true, false)]));

        Assert.True(RunsFor("holder", "enemy"));
        Assert.True(RunsFor("enemy", "holder"));
        Assert.True(RunsFor("companion", "enemy"));
        Assert.False(RunsFor("ally", "enemy"));

        bool RunsFor(string attacker, string target)
        {
            var rules = new RuleBatchContext(room, room.Board, "p2", null, new RuleHooks(), new("attack-scopes"));
            EffectRuntime.Enqueue(rules, RuleTiming.AttackDicePool, $"attack-{attacker}-{target}", new("p2", attacker,
                AttackId: $"attack-{attacker}-{target}", Values: EffectRuntime.Fields(
                    ("attack.attacker", attacker), ("attack.target", target), ("attack.targetKind", "figure"))));
            rules.Drain();
            return rules.EffectOutputs.Any(output => output.Type == "replaceDie");
        }
    }

    [Fact]
    public async Task AttachedModificationCanRespondWhenItsHolderIsDefending()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string weaponDefId = "test-weapon";
        const string modificationDefId = "test-modification";
        var weaponDef = package.Cards[0] with
        {
            Id = weaponDefId,
            Weapon = new CardWeaponDef(new AttackDef("melee", ["strike"]), ModificationSlots: 1)
        };
        var modificationDef = package.Cards[1] with
        {
            Id = modificationDefId,
            Modification = new WeaponModificationDef("melee", ["guard"])
        };
        var effect = Effect("defender-modification", "card", modificationDefId, RuleTiming.DefenseResolve,
            """{"type":"modifyRoll","roll":"current","field":"damage","delta":1}""") with
        {
            Fallback = "manual",
            TextZh = "防守改装"
        };
        var room = TestRoom(package with
        {
            Cards = [weaponDef, modificationDef, .. package.Cards.Skip(2)],
            Effects = [effect]
        });
        room.Board.Groups.Add(new("defender-group", "p2", Enemy, "演习英雄组", false, ["defender"]) { HeroId = "defender-hero" });
        room.Board.Figures.AddRange([
            NoticeFigure("attacker", "attacker-group", "p1", Unit, 1, 1),
            NoticeFigure("defender", "defender-group", "p2", Enemy, 2, 1)
        ]);
        room.Board.Zones.Add(new("p2-hero-defender-hero", "p2", "play", "英雄牌区", "all", [
            new CardView("weapon-instance", weaponDefId, true, false) { OwnedCardId = "weapon-owned" },
            new CardView("modification-instance", modificationDefId, true, false)
            {
                OwnedCardId = "modification-owned", AttachedToOwnedCardId = "weapon-owned"
            }
        ]));

        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("defender-modification"));
        EffectRuntime.Enqueue(rules, RuleTiming.DefenseResolve, "attack", new(
            FigureId: "attacker", AttackId: "attack", Values: EffectRuntime.Fields(
                ("attack.attacker", "attacker"), ("attack.target", "defender"),
                ("attack.targetKind", "figure"), ("attack.weaponCardId", "attacking-weapon"),
                ("attack.weaponOwnedCardId", "attacking-owned"))));
        rules.Drain();

        Assert.Contains(room.Board.Effects.Notices, notice => notice.Seat == "p2" && notice.Text == "需手动处理：防守改装");
    }

    [Theory]
    [InlineData("attacking-group", false, true)]
    [InlineData("other-group", false, false)]
    [InlineData("attacking-group", true, false)]
    public async Task AttachedCardGrantsPassiveAttackSightToItsGroup(string attachedGroup, bool wall, bool visible)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = package.Cards[0] with { Id = "sight-training", Name = "射击训练", NameZh = null };
        var effect = Effect("clear-shot", "card", card.Id, RuleTiming.AttackTargetCheck,
            """{"type":"modifyAttackSight","ignoreFigures":true}""");
        var map = new MapDef("hall", "走廊", 5, 1, ["....."], wall ? [new("v:3,0", "wall", false)] : [], null);
        package = package with
        {
            Cards = [.. package.Cards, card],
            Effects = [effect with { Mode = "passive", Source = effect.Source with { GroupAttachment = "attached" } }],
            Maps = [map, .. package.Maps]
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        var attacker = NoticeFigure("attacker", "attacking-group", "p1", Unit, 0, 0);
        var blocker = NoticeFigure("blocker", "other-group", "p1", Unit, 2, 0);
        var target = NoticeFigure("target", "defending-group", "p2", Enemy, 4, 0);
        room.Board.Figures.AddRange([attacker, blocker, target]);
        room.Board.Groups.AddRange([
            new(attacker.GroupId, attacker.Owner, Unit, "射击组", false, [attacker.Id]),
            new(blocker.GroupId, blocker.Owner, Unit, "观察组", false, [blocker.Id]),
            new(target.GroupId, target.Owner, Enemy, "防守组", false, [target.Id])
        ]);
        room.Board.Zones.Add(new("training", "p1", "play", "训练牌区", "all",
            [new CardView("training-card", card.Id, true, false) { AttachedToGroupId = attachedGroup }]));

        var actions = new BoardActions(room, room.Board, "p1", default);
        Assert.Equal(visible, actions.AttackOptions(attacker).Targets.Contains(target.Id));
    }

    [Fact]
    public async Task NewlyDeployedCompanionDoesNotTakeAnIndependentTurn()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var room = TestRoom(package);
        var owner = NoticeFigure("owner", "owner-group", "p1", Unit, 1, 1);
        var helper = NoticeFigure("helper", "helper-group", "p1", Unit, 2, 1);
        room.Board.Figures.AddRange([owner, helper]);
        room.Board.Groups.AddRange([
            new(owner.GroupId, "p1", Unit, "普通组", false, [owner.Id]),
            new(helper.GroupId, "p1", Unit, "同伴组", false, [helper.Id]) { CompanionOfFigureId = owner.Id }
        ]);

        Assert.Equal(owner.GroupId, Assert.Single(BoardActions.ReadyRegularActivationGroups(room.Board)).Id);
        Assert.False(ActionEngine.CanInsertGroup(room.Board, room.Board.Groups[1], "p1"));
    }

    [Theory]
    [InlineData(false, "class")]
    [InlineData(true, "class")]
    [InlineData(true, "armor")]
    [InlineData(true, "supply")]
    public async Task GeneralCardGrantsExcludeCompanions(bool companion, string kind)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = package.Cards[0] with { Id = "field-tool", ItemCategory = kind == "armor" ? "armor" : null };
        var effect = Effect("tool", "card", card.Id, RuleTiming.EffectActivate,
            """{"type":"changeMarker","markerId":"tool-charge","delta":1,"target":{"kind":"self"}}""") with
        {
            Mode = "activated",
            Source = new("card", card.Id) { GrantTo = new("playerChoice") { ObjectKind = "figure" } }
        };
        var side = new StorySide("演习方", null, null, null, null);
        var book = new Storybook("practice", "演习", null, new("演习", null), new(side, side), null, [], null, null)
        {
            Preparation = new([new("class", "heroClass", "xp", kind == "class" ? [card.Id] : [], Unit, null, null)],
                null, null, new(0, 0, 0, 0), null)
        };
        var room = TestRoom(package with { Cards = [.. package.Cards, card], Effects = [effect], Storybooks = [book] });
        room = room with { Mode = "campaign", Board = room.Board with { Story = new(book.Id, "supplies", 1) } };
        var actor = NoticeFigure("actor", "group", "p1", Unit, 1, 1);
        room.Board.Figures.Add(actor);
        room.Board.Groups.Add(new(actor.GroupId, "p1", Unit, "行动组", false, [actor.Id])
            { CompanionOfFigureId = companion ? "owner" : null });
        room.Board.Zones.Single(zone => zone.Id == "p1-play").Cards.Add(
            new CardView("tool", card.Id, true, false) { Supply = kind == "supply" });
        var window = new EffectWindow("p1", actor.Id, EffectId: effect.Id,
            Values: EffectRuntime.Fields(("activation.figure", actor.Id)));
        var trigger = new RuleTrigger(RuleTiming.EffectActivate, "activation",
            JsonSerializer.SerializeToElement(window, Database.Json), "p1");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("tool"));
        var offered = EffectRuntime.Discover(rules, trigger, offerActivated: true);
        if (companion)
            Assert.Empty(offered);
        else
            Assert.Single(offered);
    }

    [Fact]
    public async Task AttachedCardCanGrantAnActivatedEffectToItsBoundCompanion()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = package.Cards[0] with { Id = "companion-tool", Name = "同伴工具", NameZh = null };
        var effect = Effect("companion-tool-effect", "card", card.Id, RuleTiming.EffectActivate,
            """{"type":"changeMarker","markerId":"tool-charge","delta":1,"target":{"kind":"self"}}""") with
        {
            Mode = "activated",
            Source = new EffectSource("card", card.Id)
            {
                GroupAttachment = "attached",
                GrantTo = new TargetSpec("context") { Selector = "source.companion", ObjectKind = "figure" }
            }
        };
        package = package with
        {
            Cards = [.. package.Cards, card],
            Effects = [effect with { Timing = [RuleTiming.EffectActivate, RuleTiming.MoveAction] }]
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package);
        var owner = NoticeFigure("owner", "owner-group", "p1", Unit, 1, 1);
        var secondOwner = NoticeFigure("owner-2", "owner-group", "p1", Unit, 1, 1);
        var companion = NoticeFigure("companion", "companion-group", "p1", Unit, 1, 1);
        var other = NoticeFigure("other", "other-group", "p1", Unit, 1, 1);
        room.Board.Figures.AddRange([owner, secondOwner, companion, other]);
        room.Board.Groups.AddRange([
            new(owner.GroupId, owner.Owner, Unit, "主人组", false, [owner.Id, secondOwner.Id]),
            new(companion.GroupId, companion.Owner, Unit, "同伴组", false, [companion.Id])
            {
                SharedActivationWith = [Unit]
            },
            new(other.GroupId, other.Owner, Unit, "其他组", false, [other.Id])
        ]);
        room.Board.Zones.Add(new("p1-play", "p1", "play", "场上牌区", "all", [
            new CardView("tool-instance", card.Id, true, false) { AttachedToGroupId = owner.GroupId }
        ]));

        EffectWindow MoveWindow(string figureId) => new("p1", figureId,
            Values: EffectRuntime.Fields(("movement.figure", figureId)));
        var moveRules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("move-check"));
        var otherMove = new RuleTrigger(RuleTiming.MoveAction, "move-other",
            JsonSerializer.SerializeToElement(MoveWindow(other.Id), Database.Json), "p1");
        Assert.Empty(EffectRuntime.Discover(moveRules, otherMove, offerActivated: true));
        var ownerMove = new RuleTrigger(RuleTiming.MoveAction, "move-owner",
            JsonSerializer.SerializeToElement(MoveWindow(owner.Id), Database.Json), "p1");
        Assert.Single(EffectRuntime.Discover(moveRules, ownerMove, offerActivated: true));
        var companionMove = new RuleTrigger(RuleTiming.MoveAction, "move-companion",
            JsonSerializer.SerializeToElement(MoveWindow(companion.Id), Database.Json), "p1");
        Assert.Empty(EffectRuntime.Discover(moveRules, companionMove, offerActivated: true));

        var window = new EffectWindow("p1", companion.Id, EffectId: effect.Id,
            Values: EffectRuntime.Fields(("activation.figure", companion.Id)));
        var trigger = new RuleTrigger(RuleTiming.EffectActivate, "activation",
            JsonSerializer.SerializeToElement(window, Database.Json), "p1");
        var rules = new RuleBatchContext(room, room.Board, "p1", null, new RuleHooks(), new("companion-tool"));
        var discovered = Assert.Single(EffectRuntime.Discover(rules, trigger, offerActivated: true));

        Assert.Equal(companion.Id, discovered.FigureId);
        EffectRuntime.Run(rules, new(discovered.Id, trigger));

        Assert.Equal(1, room.Board.Figures.Single(figure => figure.Id == companion.Id)
            .Markers!.Single(marker => marker.Id == "tool-charge").Count);
        Assert.Null(room.Board.Figures.Single(figure => figure.Id == owner.Id).Markers);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 1)]
    public async Task AttackTargetPreviewReadsTargetMeleeCapability(bool targetMelee, bool carriedMelee,
        int expectedSources)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var attackerUnit = package.Units.Single(unit => unit.Id == Unit);
        var targetUnit = package.Units.Single(unit => unit.Id == Enemy) with
        {
            Strain = 3,
            Attack = attackerUnit.Attack with { Type = targetMelee ? "melee" : "ranged" }
        };
        var weapon = package.Cards[0] with
        {
            Id = "preview-melee-weapon",
            Weapon = new CardWeaponDef(new AttackDef("melee", ["strike"]))
        };
        var effect = Effect("target-melee-sight", "unit", Unit, RuleTiming.AttackTargeting,
            """{"type":"modifyAttackSight","ignoreFigures":true}""") with
        {
            Mode = "activated",
            Conditions = new("compare") { Ref = "attack.targetHasMelee", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) }
        };
        package = package with
        {
            Units = package.Units.Select(unit => unit.Id == Enemy ? targetUnit : unit).ToArray(),
            Cards = [.. package.Cards, weapon],
            Effects = [effect]
        };
        var room = new RoomState("preview", "code", "预览", "campaign", package, "supplies",
            DateTimeOffset.UtcNow, [], new(package.Maps[0], 1, "p1"));
        var attacker = NoticeFigure("attacker", "attacker-group", "p1", Unit, 0, 0);
        var target = NoticeFigure("target", "target-group", "p2", Enemy, 2, 0);
        room.Board.Figures.AddRange([attacker, target]);
        room.Board.Groups.AddRange([
            new(attacker.GroupId, "p1", Unit, "攻击组", false, [attacker.Id]),
            new(target.GroupId, "p2", Enemy, "目标组", false, [target.Id]) { HeroId = "target-hero" }
        ]);
        if (carriedMelee)
            room.Board.Zones.Add(new("p2-hero-target-hero", "p2", "play", "英雄牌区", "all",
                [new CardView("preview-weapon", weapon.Id, true, false) { OwnedCardId = "preview-owned" }]));

        var geometry = TableGeometry.For(room.Board, package, attacker);
        var candidate = new AttackCandidate(new("figure", target.Id), target.Label,
            [new AttackPosition(new("figure", target.Id), new Cell(2, 0), 2)], null);
        var sources = EffectRuntime.PreviewAttackSightSources(room, room.Board, geometry, attacker, attacker.Owner,
            "ranged", candidate, null, sourceEffectId: null);

        Assert.Single(sources);
        Assert.Equal(expectedSources == 1, EffectRuntime.MatchesAttackSightPreview(room, room.Board, geometry,
            attacker, attacker.Owner, "ranged", candidate, null, sources[0], sourceEffectId: null));
    }

    [Fact]
    public async Task AttackTargetConditionCanMatchTheSelectedWeaponsTraits()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var attackDie = package.Dice.First(die => die.Pool == "attack").Id;
        var scopedWeapon = package.Cards[0] with
        {
            Id = "practice-scoped-weapon",
            ItemCategory = "weapon",
            Weapon = new CardWeaponDef(new AttackDef("ranged", [attackDie])) { Traits = ["scoped"] }
        };
        var plainWeapon = package.Cards[1] with
        {
            Id = "practice-plain-weapon",
            ItemCategory = "weapon",
            Weapon = new CardWeaponDef(new AttackDef("ranged", [attackDie])) { Traits = ["plain"] }
        };
        var clearSight = Effect("trait-sight", "unit", Enemy, RuleTiming.AttackTargetCheck,
            """{"type":"modifyAttackSight","ignoreFigures":true}""") with
        {
            Mode = "passive",
            Conditions = JsonSerializer.Deserialize<ConditionExpr>(
                """{"type":"tag","ref":"attack.weapon","tag":"scoped"}""", Database.Json)
        };
        var map = new MapDef("practice-hall", "练习走廊", 5, 1, ["....."], [], null);
        package = package with
        {
            Cards = [scopedWeapon, plainWeapon, .. package.Cards.Skip(2)],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray(),
            Effects = [clearSight],
            Maps = [map, .. package.Maps]
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package) with { Mode = "campaign" };
        var attacker = NoticeFigure("attacker", "hero-group", "p2", Enemy, 0, 0);
        var blocker = NoticeFigure("blocker", "blocker-group", "p1", Unit, 2, 0);
        var target = NoticeFigure("target", "target-group", "p1", Unit, 4, 0);
        room.Board.Figures.AddRange([attacker, blocker, target]);
        room.Board.Groups.AddRange([
            new("hero-group", "p2", Enemy, "练习英雄组", false, [attacker.Id]) { HeroId = "practice-hero" },
            new(blocker.GroupId, blocker.Owner, Unit, "阻挡组", false, [blocker.Id]),
            new(target.GroupId, target.Owner, Unit, "目标组", false, [target.Id])
        ]);
        room.Board.Zones.Add(new("p2-hero-practice-hero", "p2", "play", "英雄牌区", "all", [
            new CardView("scoped-instance", scopedWeapon.Id, true, false) { OwnedCardId = "scoped-owned" },
            new CardView("plain-instance", plainWeapon.Id, true, false) { OwnedCardId = "plain-owned" }
        ]));

        var options = new BoardActions(room, room.Board, "p2", default).AttackOptions(attacker).Weapons!;

        Assert.Contains("target", options.Single(item => item.CardId == "scoped-instance").TargetIds);
        Assert.DoesNotContain("target", options.Single(item => item.CardId == "plain-instance").TargetIds);
    }

    [Fact]
    public async Task AttackOptionsCanExcludeASelectedWeaponInstance()
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var attackDie = package.Dice.First(die => die.Pool == "attack").Id;
        var firstWeapon = package.Cards[0] with
        {
            Id = "practice-first-weapon",
            ItemCategory = "weapon",
            Weapon = new CardWeaponDef(new AttackDef("ranged", [attackDie]))
        };
        var secondWeapon = package.Cards[1] with
        {
            Id = "practice-second-weapon",
            ItemCategory = "weapon",
            Weapon = new CardWeaponDef(new AttackDef("ranged", [attackDie]))
        };
        var map = new MapDef("practice-hall", "练习走廊", 5, 1, ["....."], [], null);
        package = package with
        {
            Cards = [firstWeapon, secondWeapon, .. package.Cards.Skip(2)],
            Maps = [map, .. package.Maps],
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray()
        };
        PackageValidation.Validate(package);

        var room = TestRoom(package) with { Mode = "campaign" };
        var attacker = NoticeFigure("attacker", "hero-group", "p2", Enemy, 0, 0);
        var target = NoticeFigure("target", "target-group", "p1", Unit, 4, 0);
        room.Board.Figures.AddRange([attacker, target]);
        room.Board.Groups.AddRange([
            new("hero-group", "p2", Enemy, "演习英雄组", false, [attacker.Id]) { HeroId = "practice-hero" },
            new(target.GroupId, target.Owner, Unit, "目标组", false, [target.Id])
        ]);
        room.Board.Zones.Add(new("p2-hero-practice-hero", "p2", "play", "英雄牌区", "all", [
            new CardView("first-instance", firstWeapon.Id, true, false) { OwnedCardId = "first-owned" },
            new CardView("second-instance", secondWeapon.Id, true, false) { OwnedCardId = "second-owned" }
        ]));

        var actions = new BoardActions(room, room.Board, "p2", default);
        var options = actions.AttackOptions(attacker, weaponSelector: "ranged", excludedWeaponCardId: "first-instance");

        Assert.Equal(["second-instance"], options.Weapons!.Select(item => item.CardId));
        Assert.Contains(target.Id, options.Targets);
    }

    private static FigureView NoticeFigure(string id, string groupId, string seat, string unit, int x, int y) =>
        new(id, groupId, seat, unit, "演习棋子", x, y, 1, 1, 0, 0, [], [], false);

    [Fact]
    public async Task SkirmishSetupRejectsMoreForeignFactionTaggedGroupsThanConfigured()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("validate-roster", "unit", Unit, RuleTiming.SkirmishSetupComplete,
            """{"type":"validateRoster","faction":"faction-one","tags":["auxiliary"],"maxGroups":1}""");
        var room = await Create(http, token, [effect], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Faction = "faction-one", Figures = 1 },
                "p1-unit-2" or "p1-unit-3" => unit with { Faction = "faction-two", Tags = ["auxiliary"] },
                "p1-unit-4" => unit with { Faction = "faction-two" },
                _ => unit
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var source = await red.Apply(new { type = "group.create", unitDefId = Unit, owner = "p1" }, token);
        await red.Apply(new { type = "figure.move", figureId = source.Groups[^1].FigureIds[0], x = 1, y = 1 }, token);
        var allowed = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-2", owner = "p1" }, token);
        await red.Apply(new { type = "group.create", unitDefId = "p1-unit-3", owner = "p1" }, token);
        var untagged = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-4", owner = "p1" }, token);

        var rejected = await red.Do(new { type = RuleTiming.SkirmishSetupComplete }, token);
        Assert.False(rejected.Ok);
        Assert.Contains("必须带有允许的标签", rejected.Error);
        await red.Apply(new { type = "group.remove", groupId = untagged.Groups[^1].Id }, token);
        rejected = await red.Do(new { type = RuleTiming.SkirmishSetupComplete }, token);
        Assert.False(rejected.Ok);
        Assert.Contains("不能超过 1 组", rejected.Error);
        await red.Apply(new { type = "group.remove", groupId = allowed.Groups[^1].Id }, token);
        var completed = await red.Apply(new { type = RuleTiming.SkirmishSetupComplete }, token);
        Assert.True(completed.Action.Available.All(option => option.Type != RuleTiming.SkirmishSetupComplete));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkirmishSetupAllowsAtMostOneGroupFromChosenFactionAndRejectsForbiddenPlayDeck(bool keepAllowedGroup)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var effect = Effect("allow-allied-group", "unit", Unit, RuleTiming.SkirmishSetupComplete,
            """
            { "type": "validateRoster", "faction": "home", "allowedFaction": "allied",
              "forbiddenPlayDecks": ["allied-upgrades"], "maxGroups": 1 }
            """);
        var room = await Create(http, token, [effect], package => package with
        {
            Units = package.Units.Select(unit => unit.Id switch
            {
                Unit => unit with { Faction = "home", Figures = 1 },
                "p1-unit-2" or "p1-unit-3" => unit with { Faction = "allied" },
                "p1-unit-4" => unit with { Faction = "third" },
                _ => unit
            }).ToArray(),
            Cards = [.. package.Cards, new("allied-kit", "附加装备", "allied-upgrades", 1, null, null, null)]
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        await Place(red, "p1", 1, 1, token);

        var setup = new { type = RuleTiming.SkirmishSetupComplete };
        var first = await AddGroup("p1-unit-2");
        var second = await AddGroup("p1-unit-3");
        var third = await AddGroup("p1-unit-4");
        var rejected = await red.Do(setup, token);
        Assert.False(rejected.Ok);
        Assert.Contains("必须属于允许的阵营", rejected.Error);
        await RemoveGroup(third);
        rejected = await red.Do(setup, token);
        Assert.False(rejected.Ok);
        Assert.Contains("不能超过 1 组", rejected.Error);
        await RemoveGroup(second);
        if (!keepAllowedGroup)
            await RemoveGroup(first);

        await blue.Apply(new { type = "card.add", zoneId = "p2-play", defId = "allied-kit" }, token);
        var upgrade = await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = "allied-kit" }, token);
        var card = Assert.Single(upgrade.Zones.Single(zone => zone.Id == "p1-play").Cards);
        rejected = await red.Do(setup, token);
        Assert.False(rejected.Ok);
        Assert.Contains("本方场上有阵容规则不允许的卡牌", rejected.Error);
        await red.Apply(new { type = "card.removeInstance", cardId = card.Id }, token);
        var completed = await red.Apply(setup, token);
        Assert.DoesNotContain(completed.Action.Available, option => option.Type == RuleTiming.SkirmishSetupComplete);

        async Task<string> AddGroup(string unitDefId) =>
            (await red.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token)).Groups[^1].Id;

        Task<TableView> RemoveGroup(string groupId) => red.Apply(new { type = "group.remove", groupId }, token);
    }

    [Fact]
    public async Task MovementPaymentOpensOpponentResponseAndUndoRestoresBothFigures()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var reaction = Effect("advance", "unit", Unit, RuleTiming.FigureStrainSuffered,
            """{"type":"extraMovement","target":{"kind":"self"},"points":1,"immediateOutsideActivation":true}""") with
        {
            Conditions = new("hasTargets") { Target = new("context") { Selector = "strain.figure", Relation = "enemy" } }
        };
        var room = await Create(http, token, [reaction], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 4 } : unit).ToArray()
        }, "campaign");
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var observer = (await Place(red, "p1", 2, 1, token)).FigureIds[0];
        var actor = await Place(blue, "p2", 1, 1, token);
        await blue.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var paid = await blue.Apply(new { type = "action.strainMove" }, token);
        var prompt = await red.View(view => view.Seq == paid.Seq, token);
        Assert.Contains(prompt.Action.Choice!.Options!, option => option.Id == "cell:3:1" && option.Cell is { X: 3, Y: 1 });
        var complete = await red.Apply(Choose(prompt, "cell:3:1"), token);
        Assert.Null(complete.Action.Choice);
        Assert.Equal(3, complete.Figures.Single(f => f.Id == observer).X);
        Assert.Equal(1, complete.Action.MovementPoints);
        Assert.Equal(1, complete.Figures.Single(f => f.Id == actor.FigureIds[0]).Strain);

        var undone = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(2, undone.Figures.Single(f => f.Id == observer).X);
        Assert.Equal(0, undone.Action.MovementPoints);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == actor.FigureIds[0]).Strain);
    }

    [Fact]
    public async Task ForcedStrainReportsOnlyActualIncreaseOnceAndIgnoresRecovery()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("burden", "unit", Enemy, RuleTiming.ActivationStart,
                """{"type":"strain","target":{"kind":"self"},"amount":3}""",
                """{"type":"strain","target":{"kind":"self"},"amount":1}""",
                """{"type":"recover","resource":"strain","target":{"kind":"self"},"amount":1}"""),
            Effect("count", "unit", Enemy, RuleTiming.FigureStrainSuffered,
                """{"type":"extraMovement","target":{"kind":"self"},"points":{"ref":"strain.amount"}}""",
                """{"type":"extraMovement","target":{"kind":"self"},"points":1}""")
        ], package => package with
        {
            Units = package.Units.Select(unit => unit.Id == Enemy ? unit with { Strain = 2, Health = 6 } : unit).ToArray()
        }, "campaign");
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var group = await Place(blue, "p2", 1, 1, token);
        var started = await blue.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var hero = started.Figures.Single(f => f.Id == group.FigureIds[0]);
        Assert.Equal(2, hero.Damage);
        Assert.Equal(1, hero.Strain);
        Assert.Equal(3, started.Action.MovementPoints);
    }

    [Theory]
    [InlineData("melee")]
    [InlineData("ranged")]
    [InlineData("reroll")]
    [InlineData("pass")]
    [InlineData("stay")]
    [InlineData("skip")]
    [InlineData("cancel")]
    public async Task DefenderMoveCommandRechecksTheTargetAfterRerolls(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var move = Effect("evade", "card", card, RuleTiming.AttackBeforeModifiers,
            """{"type":"move","mode":"voluntary","target":{"kind":"self"},"destination":{"kind":"playerChoice","objectKind":"space"},"optional":true,"requireCandidate":true,"resolveMovementHooks":true}""") with
        {
            Source = new("card", card) { CommandResponse = "defender" }
        };
        var modifier = Effect("accuracy", "unit", Unit, RuleTiming.AttackRoll,
            """{"type":"modifyRoll","roll":"current","field":"accuracy","delta":1}""");
        var later = Effect("later", "unit", Unit, RuleTiming.AttackBeforeSurges,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""");
        var room = await Create(http, token, [move, modifier, later], demo =>
        {
            var configured = NestedAttackPackage(demo, blueHealth: 20);
            return configured with
            {
                Maps = demo.Maps.Select(m => m with { Edges = [],
                    Terrain = Enumerable.Repeat(new string('.', m.Width), m.Height).ToArray() }).ToArray(),
                Cards = demo.Cards.Select(c => c.Id == card
                    ? c with { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } }
                    : mode == "cancel" && c.Id == "p1-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) }
                    : c).ToArray(),
                Units = configured.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Speed = 3,
                    Attack = u.Attack with { Type = mode == "melee" ? "melee" : "ranged", Dice = ["strike"],
                        Rerolls = mode is "reroll" or "pass" ? 1 : 0 } }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var victim = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand", count = 2 }, token);
        if (mode == "cancel")
            await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = victim } }, token);
        if (mode is "reroll" or "pass")
        {
            Assert.Equal("attack.reroll", view.Action.Choice?.Kind);
            view = await red.Apply(Choose(view, mode == "pass" ? "finish" : "0"), token);
        }
        Assert.Null(view.Action.Choice!.Prompt);
        Assert.Null(view.Action.Choice.Options);
        var before = Assert.Single(view.Rolls);
        Assert.Equal(0, before.Modifiers.Accuracy);
        Assert.Equal(mode == "reroll", before.Dice[0].Rerolled);
        Assert.Equal(0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        var prompt = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
        view = await blue.Apply(Choose(prompt, mode == "skip" ? "@skip" : "play"), token);
        if (mode == "cancel")
        {
            var cancel = await red.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
            view = await red.Apply(Choose(cancel, cancel.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
        }
        else if (mode != "skip")
        {
            var options = view.Action.Choice!.Options!;
            Assert.Contains(options, o => o.Id == "cell:5:1");
            Assert.DoesNotContain(options, o => o.Id == "cell:6:1");
            view = await blue.Apply(Choose(view, mode == "stay" ? "@skip" : "cell:5:1"), token);
        }
        Assert.Null(view.Action.Choice);
        var moved = mode is "melee" or "ranged" or "reroll" or "pass";
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(1, roll.Modifiers.Accuracy);
        Assert.Equal(before.Id, roll.Id);
        Assert.Equal(before.Dice, roll.Dice);
        Assert.Equal(moved ? 5 : 2, view.Figures.Single(f => f.Id == victim).X);
        // 近战移出邻接后无合法目标格，保留原测距并判为未命中。
        Assert.Equal(mode is "ranged" or "reroll" or "pass" ? 4 : 1, roll.Measure!.Distance);
        Assert.Equal(mode != "melee", roll.Tally!.Hit);
        Assert.Equal(mode == "melee" ? 0 : 2, view.Figures.Single(f => f.Id == victim).Damage);
        Assert.Equal(1, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(mode == "skip" ? 0 : 1, view.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(2, undo.Figures.Single(f => f.Id == victim).X);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == "p2-hand").Cards.Length);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FaceSelectionConsumesOneAvailableAttackReroll(bool fromEffect, bool hasReroll)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string cardId = "p1-card-01";
        var reroll = Effect("retry", "unit", Unit, RuleTiming.AttackRoll,
            """{"type":"rerollDie","pool":"attack","count":2,"choose":"required"}""");
        var room = await Create(http, token, fromEffect ? [reroll] : [], package => package with
        {
            Cards = package.Cards.Select(c => c.Id == cardId ? c with { CanSetAttackRerollFace = true } : c).ToArray(),
            Units = package.Units.Select(u => u.Id == Unit
                ? u with { Attack = u.Attack with { Dice = ["strike", "strike"], Rerolls = hasReroll && !fromEffect ? 1 : 0 } }
                : u).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-play", defId = cardId }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var view = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);
        var dice = Assert.Single(view.Rolls).Dice;
        if (!hasReroll)
        {
            Assert.DoesNotContain(view.Action.Choice?.Options ?? [], option => option.Id.StartsWith("face:"));
            Assert.False(Assert.Single(view.Zones.Single(z => z.Id == "p1-play").Cards).Exhausted);
            Assert.DoesNotContain(dice, die => die.Rerolled);
            return;
        }
        var index = Array.FindIndex(dice, die => die.Pool == "attack");
        var options = view.Action.Choice!.Options!;
        Assert.DoesNotContain(options, o => o.Id.StartsWith($"face:{index}:{dice[index].Face}:"));
        var selected = options.First(o => o.Id.StartsWith($"face:{index}:"));
        Assert.Equal(index, selected.DieIndex);
        view = await red.Apply(Choose(view, selected.Id), token);
        Assert.True(Assert.Single(view.Zones.Single(z => z.Id == "p1-play").Cards).Exhausted);
        if (fromEffect)
        {
            // 重掷后的骰面可能产生电。此时只能进入花电，不能再问最后一颗骰。
            if (view.Action.Choice is { } next)
            {
                Assert.Equal("surge", next.Kind);
                view = await red.Apply(Choose(view, "finish"), token);
            }
            Assert.Null(view.Action.Choice);
            // 最后一颗必选骰和手选骰只结算一批，各记一次。
            Assert.Single(view.Log, entry => entry.Text.Contains("第 1 颗重掷骰"));
            Assert.Single(view.Log, entry => entry.Text.Contains("第 2 颗骰"));
        }
        var final = Assert.Single(view.Rolls).Dice;
        Assert.Equal(selected.Id.Split(':')[2], final[index].Face.ToString());
        Assert.Equal(fromEffect ? 2 : 1, final.Count(die => die.Rerolled));
    }

    [Fact]
    public async Task AttackEndsWithoutRerollOrDamageWhenAttackerLeavesDuringAttackRollWindow()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("lasting-strain", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"strain","amount":2,"target":{"kind":"self"}}""")
        ], package =>
        {
            var configured = NestedAttackPackage(package, redHealth: 2);
            return configured with
            {
                Units = configured.Units.Select(unit => unit.Id == Unit
                    ? unit with { Attack = unit.Attack with { Rerolls = 1 } }
                    : unit).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await using var blue = new TableSession(app);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);

        var result = await red.Apply(new
        {
            type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] }
        }, token);

        Assert.Null(result.Action.Choice);
        Assert.True(result.Figures.Single(figure => figure.Id == attacker.FigureIds[0]).Defeated);
        Assert.Equal(0, result.Figures.Single(figure => figure.Id == defender.FigureIds[0]).Damage);
        var roll = Assert.Single(result.Rolls);
        Assert.Equal(0, roll.DamageSuffered);
        Assert.Contains(roll.AttackDetails!, detail => detail.Contains("攻击棋子已离场"));
    }

    [Theory]
    [InlineData(true, "p1", true)]
    [InlineData(false, "p1", false)]
    [InlineData(true, "p2", false)]
    public async Task FriendlySightSupportOnlyIgnoresFiguresTowardMarkedSubjects(bool marked, string owner, bool expected)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var package = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var card = package.Cards[0].Id;
        var sight = Effect("support", "card", card, RuleTiming.VisibilityCheck,
            """{"type":"ignoreFigureBlockers"}""") with
        {
            Mode = "passive",
            Conditions = new("markerCount") { Ref = "visibility.subject", MarkerId = "charge",
                Operator = "gt", Value = JsonSerializer.SerializeToElement(0) }
        };
        var room = TestRoom(package with { Effects = [sight] });
        var observer = NoticeFigure("observer", "first", "p1", Unit, 1, 1);
        var subject = NoticeFigure("subject", "last", "p2", Enemy, 3, 1) with
            { Markers = marked ? [new("charge", "充能", 1)] : [] };
        room.Board.Zones.Add(new("support", owner, "play", "支援区", "all", [new CardView("active", card, true, false)]));
        room.Board.Figures.AddRange([observer, NoticeFigure("middle", "second", "p1", Unit, 2, 1), subject]);
        Assert.Equal(expected, EffectRuntime.CanFigureSee(room, room.Board, observer, subject));
        Assert.False(EffectRuntime.CanFigureSee(room, room.Board, subject, observer));
    }

    private static RoomState TestRoom(PackageDef package) => new("room", "code", "测试房间", "skirmish",
        package, "supplies", DateTimeOffset.UtcNow, [], new(package.Maps[0], 1, "p1")
        { Trackers = [new("vp-p1", "胜利分", "p1", 0)] });

    [Theory]
    [InlineData(3, true, true, true)]
    [InlineData(4, true, true, false)]
    [InlineData(null, true, true, false)]
    [InlineData(2, false, true, false)]
    [InlineData(2, true, false, false)]
    public async Task RoundCommandReinforcesOnlyBesideSurvivingGroupMembers(int? cost, bool guard, bool survivor, bool offered)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var reinforce = Effect("reinforce", "card", card, RuleTiming.CommandCardPlay,
            """{"type":"reinforceAdjacent","tag":"guard","maxReinforceCost":3}""") with
        {
            Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
        };
        var room = await Create(http, token, [reinforce], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandWindow = RuleTiming.RoundStart, CommandRequiresMatch = true } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Figures = 3, Size = new(1, 1), Cost = 9,
                ReinforceCost = cost, Tags = guard ? ["guard"] : [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 5, 1, token);
        await Place(red, "p2", 2, 1, token);
        foreach (var id in group.FigureIds.Skip(survivor ? 1 : 0))
            await red.Apply(new { type = "figure.defeat", figureId = id }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        Assert.Equal(offered, start.Action.Choice is not null);
        Assert.Contains(start.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.DefId == card);
        if (!offered)
            return;

        var pick = await red.Apply(Choose(start, "play"), token);
        Assert.Equal(group.FigureIds.Skip(1), pick.Action.Choice!.Options!.Select(o => o.Id));
        var selected = group.FigureIds[2];
        var cells = await red.Apply(Choose(pick, selected), token);
        Assert.Equal(selected, cells.Action.Choice!.Placement!.FigureId);
        Assert.DoesNotContain(cells.Action.Choice.Options!, o => o.Id is "cell:2:1" or "cell:4:1" or "cell:1:1");
        var placed = await red.Apply(Choose(cells, "cell:1:2"), token);
        var figure = placed.Figures.Single(f => f.Id == selected);
        Assert.False(figure.Defeated);
        Assert.Equal((1, 2), (figure.X, figure.Y));
        Assert.Equal(group.Id, figure.GroupId);
        Assert.True(placed.Figures.Single(f => f.Id == group.FigureIds[1]).Defeated);
        Assert.Contains(placed.Zones.Single(z => z.Id == "p1-discard").Cards, c => c.DefId == card);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cells.Action.Choice.Id, undo.Action.Choice!.Id);
        undo = await red.Apply(new { type = "undo" }, token);
        Assert.True(undo.Figures.Single(f => f.Id == selected).Defeated);
        Assert.Contains(undo.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.DefId == card);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("last")]
    [InlineData("insert")]
    [InlineData("allies")]
    [InlineData("multiple")]
    [InlineData("cancel")]
    public async Task DefeatActionBonusCountsOnlyOpponentsInThisActivation(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var bonus = Effect("bonus", "card", card, RuleTiming.CommandCardPlay,
            """{"type":"extraAction","target":{"kind":"self"},"perHostileDefeat":true}""") with
        {
            Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
        };
        List<EffectDef> effects = [bonus];
        if (mode is "multiple" or "allies")
            effects.Add(Effect("area", "unit", Unit, RuleTiming.MoveAction,
                $$$"""
                {"type":"forEachTarget","target":{"kind":"{{{(mode == "multiple" ? "enemy" : "ally")}}}","objectKind":"figure","minRange":1,"range":1},
                 "limit":8,"operations":[{"type":"damage","amount":2,"target":{"kind":"context","selector":"iteration.target"}}]}
                """) with
            {
                Conditions = new("compare") { Ref = "movement.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            });
        if (mode == "insert")
            effects.Add(Effect("insert", "unit", Unit, RuleTiming.ActivationStart,
                """{"type":"insertAction","target":{"kind":"self"},"actionKind":"attack"}"""));
        var room = await Create(http, token, [.. effects], demo =>
        {
            var configured = NestedAttackPackage(demo, redHealth: 2, blueHealth: 2);
            return configured with
            {
                Cards = demo.Cards.Select(c => c.Id == card ? c with
                    { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } }
                    : mode == "cancel" && c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) }
                    : c).ToArray(),
                Units = configured.Units.Select(u => u with { Figures = 1, Size = new(1, 1),
                    Attack = u.Attack with { Type = "melee", Dice = ["strike"] } }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = await Place(blue, "p2", 2, 1, token);
        await Place(blue, "p2", 5, 1, token);
        if (mode is "multiple" or "allies")
            await Place(red, mode == "multiple" ? "p2" : "p1", 1, 2, token);
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var added = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var cardId = Assert.Single(added.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        Assert.False((await red.Do(play, token)).Ok);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode == "last")
            view = await red.Apply(new { type = "activation.setActions", actionsLeft = 1 }, token);
        if (mode is not ("before" or "insert"))
        {
            view = await red.Apply(play, token);
            if (mode == "cancel")
            {
                var pending = await blue.View(v => v.Action.Choice?.Options is not null, token);
                var option = pending.Action.Choice!.Options!.Single(o => o.Id != "@skip");
                view = await blue.Apply(Choose(pending, option.Id), token);
            }
            Assert.Equal(mode == "last" ? 1 : 2, view.Action.ActionsLeft);
        }

        view = mode switch
        {
            "insert" => await red.Apply(Choose(view, "attack"), token),
            "multiple" or "allies" => await red.Apply(new { type = "action.move" }, token),
            _ => await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
                target = new { kind = "figure", id = target.FigureIds[0] } }, token)
        };
        Assert.Equal(mode == "multiple" ? 2 : 1, view.Figures.Count(f => f.Defeated));
        if (mode is "before" or "insert")
        {
            Assert.Equal(mode == "insert" ? 2 : 1, view.Action.ActionsLeft);
            view = await red.Apply(play, token);
        }
        var expected = mode switch { "insert" or "multiple" => 3, "allies" or "cancel" or "last" => 1, _ => 2 };
        Assert.Equal(expected, view.Action.ActionsLeft);
        Assert.Equal(mode == "insert" ? 0 : mode == "last" ? 2 : 1, view.Action.ActionIndex);
        var undo = await red.Apply(new { type = "undo" }, token);
        if (mode is "before" or "insert")
        {
            Assert.Equal(expected - 1, undo.Action.ActionsLeft);
            Assert.Equal(expected, (await red.Apply(play, token)).Action.ActionsLeft);
        }
        else
        {
            Assert.DoesNotContain(undo.Figures, f => f.Defeated);
            Assert.Equal(mode == "last" ? 1 : 2, undo.Action.ActionsLeft);
        }
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(null, true)]
    [InlineData(2, false)]
    public async Task ActiveReinforcementShufflesPlayedCopyOnlyAfterPlacement(int? cost, bool defeated)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var reinforce = Effect("restore", "card", card, RuleTiming.CommandCardPlay,
            """{"type":"reinforceAdjacent","tag":"guard","shuffleSource":true}""") with
        {
            Cost = new("action", 1),
            Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
        };
        var room = await Create(http, token, [reinforce], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Figures = 2, Size = new(1, 1), Cost = 10,
                ReinforceCost = cost, Tags = ["guard"] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var group = await Place(red, "p1", 1, 1, token);
        var actor = await Place(red, "p1", 5, 1, token);
        var lost = group.FigureIds[1];
        if (defeated)
            await red.Apply(new { type = "figure.defeat", figureId = lost }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02", count = 4 }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card, count = 2 }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var hand = start.Zones.Single(z => z.Id == "p1-hand").Cards;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId = hand[1].Id, figureId = actor.FigureIds[0] } } };
        if (!defeated)
        {
            Assert.Contains("没有可增援", (await red.Do(play, token)).Error);
            return;
        }
        var cells = await red.Apply(play, token);
        Assert.Equal(lost, cells.Action.Choice!.Placement!.FigureId);
        Assert.Single(cells.Zones.Single(z => z.Id == "p1-play").Cards, c => c.Id == hand[1].Id);
        var placed = await red.Apply(Choose(cells, "cell:1:2"), token);
        Assert.False(placed.Figures.Single(f => f.Id == lost).Defeated);
        Assert.Equal(1, placed.Action.ActionsLeft);
        Assert.Empty(placed.Zones.Single(z => z.Id == "p1-discard").Cards);
        Assert.Empty(placed.Zones.Single(z => z.Id == "p1-play").Cards);
        Assert.Equal(hand[0].Id, Assert.Single(placed.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
        var deck = placed.Zones.Single(z => z.Id == "p1-deck").Cards;
        Assert.Equal(5, deck.Length);
        Assert.All(deck, c => Assert.Null(c.DefId));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cells.Action.Choice.Id, undo.Action.Choice!.Id);
        Assert.Single(undo.Zones.Single(z => z.Id == "p1-play").Cards, c => c.Id == hand[1].Id);
        undo = await red.Apply(new { type = "undo" }, token);
        Assert.True(undo.Figures.Single(f => f.Id == lost).Defeated);
        Assert.Equal(2, undo.Action.ActionsLeft);
        Assert.Equal(hand, undo.Zones.Single(z => z.Id == "p1-hand").Cards);
        Assert.Equal(start.Zones.Single(z => z.Id == "p1-deck").Cards, undo.Zones.Single(z => z.Id == "p1-deck").Cards);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 11)]
    public async Task DirectDefeatKeepsDefeatWindowWithoutSufferingDamage(bool direct, int expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("strike", "unit", Unit, RuleTiming.ActivationStart, direct
                ? """{"type":"defeat","target":{"kind":"enemy","range":1}}"""
                : """{"type":"damage","target":{"kind":"enemy","range":1},"amount":3}"""),
            Effect("injured", "unit", Unit, RuleTiming.FigureDamageSuffered,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":10}"""),
            Effect("before-loss", "unit", Unit, RuleTiming.FigureBeforeDefeat,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""")
        ], package => NestedAttackPackage(package, blueHealth: 3));
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = (await Place(red, "p2", 2, 1, token)).FigureIds[0];
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.True(view.Figures.Single(f => f.Id == target).Defeated);
        Assert.Equal(expected, view.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(5, 36, false, false)]
    [InlineData(6, 37, false, false)]
    [InlineData(1, 39, false, false)]
    [InlineData(5, 0, true, false)]
    [InlineData(5, 0, false, true)]
    public async Task HalfVictoryPointsApplyOnlyToConfirmedGroupLoss(int cost, int initial, bool replace, bool multi)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var command = Effect("retire", "card", card, RuleTiming.CommandCardPlay,
            """
            {"type":"defeat","halfVictoryPoints":true,
             "target":{"kind":"playerChoice","objectKind":"figure","relation":"ally","includeSelf":true,"range":2}}
            """) with
        {
            Cost = new("action", 1),
            Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
        };
        var rescue = Effect("rescue", "unit", Unit, RuleTiming.FigureBeforeDefeat,
            """{"type":"choose","choiceId":"save","source":[{"id":"yes","label":"恢复"}],"required":false,"prompt":"是否恢复"}""",
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.save","operator":"eq","value":"yes"},
             "then":[{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":2}]}]}
            """) with
        {
            Mode = "replacement",
            Conditions = new("compare") { Ref = "source.figure", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "defeat.figure" }) }
        };
        var room = await Create(http, token, [command, rescue], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Figures = multi ? 2 : 1, Size = new(1, 1), Cost = cost }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var group = await Place(red, "p1", 3, 1, token);
        var target = group.FigureIds[0];
        if (multi)
            await red.Apply(new { type = "figure.move", figureId = group.FigureIds[1], x = 4, y = 1 }, token);
        await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        if (initial > 0)
            await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p2", delta = initial }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var cardId = Assert.Single(start.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
        var pick = await red.Apply(new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } }, token);
        Assert.Equal(new[] { actor.FigureIds[0], target }.Order(), pick.Action.Choice!.Options!.Select(o => o.Id).Order());
        var pending = await red.Apply(Choose(pick, target), token);
        var done = await red.Apply(Choose(pending, replace ? "yes" : "@skip"), token);
        Assert.Null(done.Action.Choice);
        var points = initial + (replace || multi ? 0 : cost / 2);
        Assert.Equal(points, done.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(points >= 40, done.SkirmishResult is not null);
        Assert.Equal(!replace, done.Figures.Single(f => f.Id == target).Defeated);
        var board = Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive()).Board;
        Assert.Equal(replace || multi ? 0L : cost, board.SkirmishDefeatedCosts!.GetValueOrDefault("p2"));
        if (multi)
        {
            var later = await red.Apply(new { type = "figure.defeat", figureId = group.FigureIds[1] }, token);
            Assert.Equal(cost, later.Trackers.Single(t => t.Id == "vp-p2").Value);
            await red.Apply(new { type = "undo" }, token);
        }
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(initial, undo.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.False(undo.Figures.Single(f => f.Id == target).Defeated);
        Assert.Null(undo.SkirmishResult);
        Assert.Equal(2, undo.Action.ActionsLeft);
        Assert.Contains(undo.Zones.Single(z => z.Id == "p1-hand").Cards, c => c.Id == cardId);
    }

    [Theory]
    [InlineData("play", 5, 3)]
    [InlineData("floor", 1, 0)]
    [InlineData("half", 6, 2)]
    [InlineData("skip", 5, 5)]
    [InlineData("cancel", 5, 5)]
    [InlineData("unique", 5, 5)]
    [InlineData("partial", 5, 0)]
    [InlineData("wrong", 5, 5)]
    [InlineData("last", 5, 3)]
    public async Task GroupDefeatCommandResolvesBeforeScoring(string mode, int cost, int points)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var response = Effect("discount", "card", card, RuleTiming.FigureDefeated,
            """{"type":"reduceDefeatPoints","amount":2}""") with
        {
            Source = new("card", card) { CommandResponse = "nonUniqueGroupDefeated" }
        };
        var loss = Effect("loss", "card", "p1-card-01", RuleTiming.CommandCardPlay,
            mode == "half"
                ? """{"type":"defeat","target":{"kind":"playerChoice","relation":"enemy"},"halfVictoryPoints":true}"""
                : """{"type":"defeat","target":{"kind":"playerChoice","relation":"enemy"}}""") with
        {
            Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
        };
        var room = await Create(http, token, [response, loss], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with { Cost = 0 }
                : c.Id == "p1-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray(),
            Units = demo.Units.Select(u => u.Id == Enemy ? u with { Cost = cost, Unique = mode == "unique",
                Figures = mode == "partial" ? 2 : 1, Size = new(1, 1) } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        await Place(red, "p1", 1, 1, token);
        var group = await Place(blue, "p2", 2, 1, token);
        if (mode == "partial")
            await blue.Apply(new { type = "figure.move", figureId = group.FigureIds[1], x = 2, y = 2 }, token);
        if (mode is not ("last" or "unique"))
            await Place(blue, "p2", 4, 1, token);
        var actor = mode == "wrong" ? red : blue;
        var zoneId = mode == "wrong" ? "p1-hand" : "p2-hand";
        var hand = await actor.Apply(new { type = "card.add", defId = card, zoneId, count = 2 }, token);
        var copy = hand.Zones.Single(z => z.Id == zoneId).Cards[0].Id;
        Assert.Contains("全灭", (await actor.Do(new { type = "card.playCommands",
            plays = new[] { new { cardId = copy } } }, token)).Error);
        if (mode == "cancel")
            await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-02" }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-01" }, token);
        await red.Apply(new { type = "tracker.adjust", trackerId = "vp-p1", delta = 36 }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var id = start.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == "p1-card-01").Id;
        var pick = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId = id } } }, token);
        var done = mode is "last" or "unique" ? pick : await red.Apply(Choose(pick, group.FigureIds[0]), token);
        if (mode is not ("unique" or "partial" or "wrong"))
        {
            Assert.Null(done.Action.Choice!.Options);
            Assert.Null(done.Action.Choice.Prompt);
            Assert.Null(done.SkirmishResult);
            Assert.Equal(36, done.Trackers.Single(t => t.Id == "vp-p1").Value);
            // 选目标和响应在同一批次，共用序号。只取持牌方可操作的那次推送。
            var offer = await blue.View(v => v.Seq == done.Seq && v.Action.Choice?.Options is not null, token);
            var reply = await blue.Apply(Choose(offer, mode == "skip" ? "@skip" : "play"), token);
            done = await red.View(v => v.Seq == reply.Seq, token);
            if (mode == "cancel")
                done = await red.Apply(Choose(done, done.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
        }
        Assert.Null(done.Action.Choice);
        Assert.Equal(36 + points, done.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(mode is "last" or "unique" || points >= 4, done.SkirmishResult is not null);
        var spent = mode is "play" or "cancel" or "floor" or "half" or "last";
        Assert.Equal(spent ? 1 : 0, done.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Null(undo.SkirmishResult);
        Assert.Equal(36, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.False(undo.Figures.Single(f => f.Id == group.FigureIds[0]).Defeated);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == zoneId).Cards.Length - (mode == "wrong" ? 1 : 0));
    }

    [Theory]
    [InlineData("self")]
    [InlineData("ally")]
    [InlineData("skip")]
    [InlineData("cancel")]
    [InlineData("direct")]
    [InlineData("move")]
    [InlineData("stay")]
    [InlineData("enter")]
    [InlineData("ranged")]
    public async Task BeforeLossCommandResumesTheOriginalAttack(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var counter = mode is "enter" or "move" or "stay" or "ranged";
        var response = counter
            ? Effect("counter", "card", card, RuleTiming.FigureBeforeDefeat,
                """
                {"type":"move","target":{"kind":"self"},"mode":"voluntarySpaces","points":2,"resolveMovementHooks":true,
                 "destination":{"kind":"playerChoice","objectKind":"space"}}
                """,
                """{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"melee"}""") with
            {
                Conditions = new("compare") { Ref = "source.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "defeat.figure" }) }
            }
            : Effect("save", "card", card, RuleTiming.FigureBeforeDefeat,
                """{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":3}]}""") with
            {
                Mode = "replacement",
                Conditions = new("hasTargets") { Target = new("context")
                    { Selector = "defeat.figure", Relation = "ally", IncludeSelf = true, Range = 3 } }
            };
        response = response with { Source = new("card", card) { CommandResponse = "support" } };
        var direct = Effect("loss", "card", "p1-card-01", RuleTiming.CommandCardPlay,
            """{"type":"defeat","target":{"kind":"playerChoice","relation":"enemy"}}""");
        var entry = Effect("entry", "scenario", "supplies", RuleTiming.FigureEnterSpace,
            """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""");
        var room = await Create(http, token, mode == "enter" ? [response, direct, entry] : [response, direct], demo =>
        {
            var configured = NestedAttackPackage(demo, blueHealth: 4);
            return configured with
            {
                Cards = demo.Cards.Select(c => c.Id == card
                    ? c with { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } }
                    : c.Id == "p1-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray(),
                Units = configured.Units.Select(u => u.Id == Enemy
                    ? u with { Figures = 1, Cost = 5, Attack = u.Attack with { Type = mode == "ranged" ? "ranged" : "melee" } }
                    : u).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var victim = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        var helper = (await Place(blue, "p2", 5, 1, token)).FigureIds[0];
        await Place(blue, "p2", 6, 1, token);
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand", count = 2 }, token);
        if (mode is "direct" or "cancel")
            await red.Apply(new { type = "card.add", zoneId = "p1-hand",
                defId = mode == "cancel" ? "p1-card-02" : "p1-card-01" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        if (mode == "direct")
        {
            var id = Assert.Single(start.Zones.Single(z => z.Id == "p1-hand").Cards).Id;
            var pick = await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId = id } } }, token);
            var defeated = await red.Apply(Choose(pick, victim), token);
            Assert.Null(defeated.Action.Choice);
            Assert.True(defeated.Figures.Single(f => f.Id == victim).Defeated);
            return;
        }
        var hidden = await red.Apply(new { type = "attack.declare", attackerFigureId = attacker.FigureIds[0],
            target = new { kind = "figure", id = victim } }, token);
        Assert.Null(hidden.Action.Choice!.Options);
        Assert.Null(hidden.Action.Choice.Prompt);
        var prompt = await blue.View(v => v.Seq == hidden.Seq && v.Action.Choice?.Options is not null, token);
        var users = prompt.Action.Choice!.Options!.Where(o => o.Id != "@skip").Select(o => o.Id).Order();
        Assert.Equal((counter ? new[] { victim } : new[] { victim, helper }).Order(), users);
        var done = await blue.Apply(Choose(prompt, mode switch { "skip" => "@skip", "ally" => helper, _ => victim }), token);
        if (mode == "cancel")
        {
            var cancel = await red.View(v => v.Action.Choice?.Options is not null, token);
            done = await red.Apply(Choose(cancel, cancel.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
        }
        if (counter)
            done = await blue.Apply(Choose(done, mode is "enter" or "move" ? "cell:1:2" : "@skip"), token);
        Assert.Null(done.Action.Choice);
        var saved = mode is "self" or "ally";
        var figure = done.Figures.Single(f => f.Id == victim);
        Assert.Equal(!saved, figure.Defeated);
        if (saved)
            Assert.Equal(1, figure.Damage);
        Assert.Equal(saved ? 0 : 5, done.Trackers.Single(t => t.Id == "vp-p1").Value);
        if (mode == "enter")
            Assert.Equal(1, done.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(mode is "move" or "stay" or "enter" ? 2 : 1, done.Rolls.Count);
        Assert.All(done.Rolls, roll => Assert.True(roll.Applied));
        Assert.Equal(mode == "skip" ? 0 : 1, done.Zones.Single(z => z.Id == "p2-discard").Cards.Length);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(0, undo.Figures.Single(f => f.Id == victim).Damage);
        Assert.Equal(2, undo.Zones.Single(z => z.Id == "p2-hand").Cards.Length);
    }

    [Theory]
    [InlineData("west", false, true)]
    [InlineData("east", false, false)]
    [InlineData("west", true, false)]
    [InlineData(null, false, false)]
    public async Task RoundCommandUsesChosenTileAtRoundEnd(string? tile, bool move, bool attacks)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var later = Effect("late", "card", card, RuleTiming.RoundEnd,
            """
            {"type":"extraAttack","attacker":{"kind":"ally","objectKind":"figure","onCommandTile":true},
             "target":{"kind":"enemy","objectKind":"figure","onCommandTile":true},"requireCandidate":true}
            """) with { Source = new("card", card) { CommandThisRound = true } };
        var room = await Create(http, token, [later], demo => demo with
        {
            Maps = demo.Maps.Select(m => m with { TileCells = tile is null ? null : new()
                { ["west"] = [[1, 1], [2, 1]], ["east"] = [[1, 2], [2, 2]] } }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandWindow = RuleTiming.RoundStart, CommandChooseTile = true } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 30, Size = new(1, 1), Surges = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var ally = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        if (tile is null)
        {
            Assert.Null(start.Action.Choice);
            return;
        }
        var pick = await red.Apply(Choose(start, "play"), token);
        Assert.Equal(2, pick.Action.Choice!.Options!.Length);
        var played = await red.Apply(Choose(pick, tile), token);
        Assert.Contains(played.Zones.Single(z => z.Id == "p1-discard").Cards, c => c.DefId == card);
        if (move)
        {
            await red.Apply(new { type = "activation.start", groupId = ally.Id }, token);
            await red.Apply(new { type = "action.move" }, token);
            await red.Apply(new { type = "figure.move", figureId = ally.FigureIds[0], x = 1, y = 2 }, token);
            await red.Apply(new { type = "activation.end" }, token);
        }
        var end = await red.Apply(new { type = "round.end" }, token);
        Assert.Equal(attacks ? 1 : 0, end.Rolls.Count);
        if (attacks)
            Assert.Equal(enemy.FigureIds[0], end.Rolls.Single().Target!.Id);
        Assert.Equal(2, end.Round);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(1, undo.Round);
        Assert.Empty(undo.Rolls);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task RoundCommandChecksWholeDefenderFootprint(int width, bool inside)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        EffectDef Bonus(bool exterior, int amount) => Effect($"cover-{amount}", "card", card, RuleTiming.AttackRoll,
            $$"""{"type":"modifyRoll","field":"block","roll":"attack","delta":{{amount}}}""") with
        {
            Source = new("card", card) { CommandThisRound = true },
            Conditions = new("hasTargets") { Target = new("target") { ObjectKind = "figure", Exterior = exterior } }
        };
        var room = await Create(http, token, [Bonus(false, 1), Bonus(true, 2)], demo => demo with
        {
            Maps = demo.Maps.Select(m => m with { InteriorCells = [[2, 1]] }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card ? c with { CommandWindow = RuleTiming.RoundStart } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(u.Id == "p2-unit-1" ? width : 1, 1), Health = 30 }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var ally = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(Choose(start, "play"), token);
        await red.Apply(new { type = "activation.start", groupId = ally.Id }, token);
        var attack = await red.Apply(new { type = "attack.declare", attackerFigureId = ally.FigureIds[0],
            target = new { kind = "figure", id = enemy.FigureIds[0] } }, token);
        if (width > 1)
            attack = await red.Apply(Choose(attack, "0"), token);
        Assert.Equal(inside ? 1 : 2, Assert.Single(attack.Rolls).Modifiers.Block);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundCommandChecksConditionsBeforeOfferingTheHand(bool eligible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var award = Effect("award", "card", card, RuleTiming.CommandCardPlay,
            """{"type":"resource","resourceId":"vp-p1","target":"owner","delta":1}""") with
        {
            Conditions = new("all") { All = [
                new("compare") { Ref = "card.firstPlayThisRound", Operator = "eq", Value = JsonSerializer.SerializeToElement(true) },
                new("hasTargets") { Target = new("ally") { ObjectKind = "figure", IncludeSelf = true, Tags = ["guard"] } }
            ] }
        };
        var room = await Create(http, token, [award], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandWindow = RuleTiming.RoundStart, CommandRequiresMatch = true } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Tags = eligible ? ["guard"] : [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await Place(red, "p1", 1, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var view = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        Assert.Equal(eligible, view.Action.Choice is not null);
        if (eligible)
            view = await red.Apply(Choose(view, "play"), token);
        Assert.Equal(eligible ? 1 : 0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(!eligible, view.Zones.Single(z => z.Id == "p1-hand").Cards.Any(c => c.DefId == card));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundCommandRemainsAttachedUntilDefeatOrRoundEnd(bool attack)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        const string heal = """{"type":"recover","resource":"damage","amount":2,"target":{"kind":"self","objectKind":"figure"}}""";
        const string discard = """{"type":"discard","card":"source.card"}""";
        var source = new EffectSource("card", card) { GroupAttachment = "attached" };
        var room = await Create(http, token, [
            Effect("save", "card", card, RuleTiming.FigureBeforeDefeat,
                $$"""{"type":"replaceDefeat","operations":[{{heal}},{{discard}}]}""") with
            {
                Mode = "replacement", Source = source,
                Conditions = new("compare") { Ref = "defeat.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            },
            Effect("guard-bonus", "card", card, RuleTiming.AttackDeclare,
                """{"type":"pierce","roll":"attack","amount":1}""") with
                { Source = source, Visibility = "owner", LogZh = "结算「定距环」。" },
            Effect("expire", "card", card, RuleTiming.RoundEnd, heal, discard) with { Source = source }
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with { NameZh = "定距环", CommandWindow = RuleTiming.RoundStart,
                CommandAttachToUserGroup = true, CommandUser = new(null, null, null) { Unique = true } } : c).ToArray(),
            Dice = demo.Dice.Select(d => d.Id == "strike" ? d with
                { Faces = Enumerable.Repeat(new DieFace(1, 0, 0, 0, 0, 0, null), 6).ToArray() } : d).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Health = 5, Figures = 1, Unique = true,
                Attack = new("melee", ["strike"]), Defense = [], Surges = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var group = await Place(blue, "p2", 2, 1, token);
        var figureId = group.FigureIds[0];
        await blue.Apply(new { type = "figure.adjust", figureId, damage = 4 }, token);
        var hand = await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = card }, token);
        var id = hand.Zones.Single(z => z.Id == "p2-hand").Cards.Single(c => c.DefId == card).Id;
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var request = await blue.View(v => v.Seq == start.Seq, token);
        var view = await blue.Apply(Choose(request, figureId), token);
        CardView In(TableView state, string kind) => state.Zones.Single(z => z.Id == "p2-" + kind).Cards.Single(c => c.Id == id);
        Assert.Equal(group.Id, In(view, "play").AttachedToGroupId);
        if (attack)
        {
            await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
            view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
                target = new { kind = "figure", id = figureId } }, token);
            var detail = Assert.Single(view.Log, line => line.Text.Contains("本次攻击增加 1 点穿透"));
            Assert.Contains("「", detail.Text);
            var other = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Contains(other.Log, line => line.Text == detail.Text);
            Assert.DoesNotContain(other.Log, line => line.Text.Contains("生效，结算「定距环」"));
        }
        else
        {
            view = await red.Apply(new { type = "round.end" }, token);
            Assert.Equal(2, view.Round);
        }
        var saved = view.Figures.Single(f => f.Id == figureId);
        Assert.False(saved.Defeated);
        Assert.Equal(attack ? 3 : 2, saved.Damage);
        Assert.Null(In(view, "discard").AttachedToGroupId);
        Assert.False(In(view, "discard").CommandAttachment);
        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(group.Id, In(restored, "play").AttachedToGroupId);
        Assert.Equal(4, restored.Figures.Single(f => f.Id == figureId).Damage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RoundCommandGrantsOnlyItsUserATraitAndSurvivesDiscard(bool play, bool expire)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string id = "p1-card-01";
        var grant = Effect("training", "card", id, RuleTiming.CommandCardPlay,
            """{"type":"applyCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"trained","duration":{"type":"round"}}""");
        var later = Effect("support", "card", id, RuleTiming.AttackRoll,
            """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
        {
            Source = new("card", id) { CommandThisRound = true }
        };
        var room = await Create(http, token, [grant, later], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("trained", "训练", "#554433") { GrantedTags = ["pilot"] }],
            Units = demo.Units.Select(u => u with { Health = 30, Tags = ["guard"] }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id switch
            {
                id => c with { CommandWindow = RuleTiming.RoundStart, CommandUser = new(null, null, ["guard"]) },
                "p1-card-02" => c with { CommandUser = new(null, null, ["pilot", "guard"]) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var user = (await Place(red, "p1", 1, 2, token)).FigureIds[0];
        var ally = await Place(red, "p1", 1, 1, token);
        var defender = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = id }, token);
        await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = "p1-card-02" }, token);
        var start = await red.Apply(new { type = "skirmish.setupComplete" }, token);
        var second = start.Zones.Single(z => z.Id == "p1-hand").Cards.Single(c => c.DefId == "p1-card-02").Id;
        var table = await red.Apply(new { type = "choice.resolve", choiceId = start.Action.Choice!.Id,
            optionId = play ? user : "@skip", seq = start.Seq, requestId = Guid.NewGuid().ToString("N") }, token);
        object Use(string figureId) => new { type = "card.playCommands", plays = new[] { new { cardId = second, figureId } } };
        Assert.False((await red.Do(Use(ally.FigureIds[0]), token)).Ok);
        if (expire)
        {
            await red.Apply(new { type = "round.end" }, token);
            table = await blue.Apply(new { type = "round.end" }, token);
        }
        Assert.Equal(play && !expire, table.Figures.Single(f => f.Id == user).Conditions.Contains("trained"));
        if (play && !expire)
            await red.Apply(Use(user), token);
        else
            Assert.False((await red.Do(Use(user), token)).Ok);
        await red.Apply(new { type = "activation.start", groupId = ally.Id }, token);
        var attack = await red.Apply(new { type = "attack.declare", attackerFigureId = ally.FigureIds[0],
            target = new { kind = "figure", id = defender.FigureIds[0] } }, token);
        Assert.Equal(play && !expire ? 1 : 0, attack.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VoluntaryExitChecksTheSourceCellButDoesNotBlockPushes(bool adjacent)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var apply = adjacent
            ? """{"type":"applyCondition","conditionId":"anchor","target":{"kind":"self"},"duration":{"type":"round"}}"""
            : """{"type":"applyCondition","conditionId":"anchor","target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"},"duration":{"type":"round"}}""";
        var room = await Create(http, token, [
            Effect("hold", "card", "p1-card-01", RuleTiming.CommandCardPlay, apply) with { Cost = new("action", 1) },
            Effect("push", "card", "p1-card-02", RuleTiming.CommandCardPlay, """
                {"type":"move","target":{"kind":"enemy","objectKind":"figure","range":1},"mode":"push","points":2,
                 "destination":{"kind":"playerChoice","objectKind":"space","anchor":"source.figure","range":2}}
                """)
        ], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("anchor", "警戒", "#554433")
                { PreventVoluntaryExit = !adjacent, PreventAdjacentSmallEnemyExit = adjacent }],
            Cards = demo.Cards.Select(c => c.Id switch
            {
                "p1-card-01" => c with { CommandUser = new(null, null, null) { AdjacentEnemy = true } },
                "p1-card-02" => c with { CommandUser = new(null, null, null) { DuringActivation = true } },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 3, 0, token);
        var other = await Place(red, "p1", 2, 0, token);
        var enemy = (await Place(red, "p2", 5, 1, token)).FigureIds[0];
        await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var view = await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, token);
        var hand = view.Zones.Single(z => z.Id == "p1-hand").Cards;
        object Play(int index, GroupView group) => new { type = "card.playCommands",
            plays = new[] { new { cardId = hand[index].Id, figureId = group.FigureIds[0] } } };
        async Task<IReadOnlyList<ReachCell>> Reach(string id, int points) =>
            (await red.Invoke<ReachView>("QueryReach", [id, points], token)).Cells;
        Assert.False((await red.Do(Play(1, actor), token)).Ok);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.False((await red.Do(Play(1, other), token)).Ok);
        var far = (await red.Commands(token)).Cards.Single(c => c.CardId == hand[0].Id);
        Assert.False(far.Playable);
        Assert.Equal("没有相邻的敌方棋子", far.Reason);
        Assert.Equal(far.Reason, (await red.Do(Play(0, actor), token)).Error);
        await red.Apply(new { type = "figure.move", figureId = enemy, x = 3, y = 1, reason = "调整站位" }, token);
        Assert.Contains(actor.FigureIds[0], (await red.Commands(token)).Cards.Single(c => c.CardId == hand[0].Id).FigureIds);
        var held = await red.Apply(Play(0, actor), token);
        Assert.Equal(1, held.Action.ActionsLeft);
        Assert.DoesNotContain(await Reach(enemy, 2), c => c.Cost > 0);
        Assert.Contains(await Reach(other.FigureIds[0], 1), c => c.Cost > 0);
        var pending = await red.Apply(Play(1, actor), token);
        var pushed = await red.Apply(Choose(pending, "cell:5:1"), token);
        Assert.Equal(5, pushed.Figures.Single(f => f.Id == enemy).X);
        var reachable = await Reach(enemy, 2);
        Assert.Equal(adjacent, reachable.Any(c => c.X == 4 && c.Y == 1));
        Assert.DoesNotContain(reachable, c => c.X == 3 && c.Y == 1);
        await red.Apply(new { type = "undo" }, token);
        Assert.DoesNotContain(await Reach(enemy, 2), c => c.Cost > 0);
        await red.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "round.end" }, token);
        Assert.Contains(await Reach(enemy, 1), c => c.Cost > 0);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PairRestrictionOnlyBlocksDeclarationsBetweenTheChosenFigures(bool expire, bool alone)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("truce", "card", "p1-card-01", RuleTiming.CommandCardPlay,
                """{"type":"preventMutualAttacks"}""") with { Cost = new("action", 1) },
            Effect("boost", "unit", "p2-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"surge","delta":1}""")
        ], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id == "p1-unit-1" ? u with { Health = 20, Defense = [] }
                : u.Id == "p2-unit-1" ? u with { Attack = new("melee", ["strike"]),
                    Surges = [new(1, 1, 0, null) { Cleave = 1 }] } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == "p1-card-01"
                ? c with { CommandUser = new(null, null, null) { VisibleOpposingPair = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var ally = alone ? actor : await Place(red, "p1", 2, 1, token);
        var created = await red.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token);
        var enemy = created.Groups[^1];
        var hand = await red.Apply(new { type = "card.add", defId = "p1-card-01", zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var missing = Assert.Single((await red.Commands(token)).Cards);
        Assert.False(missing.Playable);
        Assert.Equal("视线内需要同时有友方和敌方棋子", missing.Reason);
        Assert.Equal(missing.Reason, (await red.Do(play, token)).Error);
        await red.Apply(new { type = "figure.move", figureId = enemy.FigureIds[0], x = 1, y = 2, reason = "调整站位" }, token);
        Assert.Contains(actor.FigureIds[0], Assert.Single((await red.Commands(token)).Cards).FigureIds);
        var a = ally.FigureIds[0];
        var b = enemy.FigureIds[0];
        var first = await red.Apply(play, token);
        var second = await red.Apply(Choose(first, b), token);
        Assert.Contains(second.Action.Choice!.Options!, option => option.Id == actor.FigureIds[0]);
        var applied = await red.Apply(Choose(second, a), token);
        Assert.Equal(1, applied.Action.ActionsLeft);
        if (alone)
            return;
        await red.Apply(new { type = "activation.end" }, token);
        if (expire)
            await red.Apply(new { type = "round.end" }, token);
        var options = await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        var targets = options.Action.Available.Single(action => action.Type == "attack").TargetIds!;
        Assert.Contains(actor.FigureIds[0], targets);
        Assert.Equal(expire, targets.Contains(a));
        if (expire)
            return;
        object Attack(string from, string to) => new { type = "attack.declare", attackerFigureId = from,
            target = new { kind = "figure", id = to } };
        Assert.False((await blue.Do(Attack(b, a), token)).Ok);
        var roll = await blue.Apply(Attack(b, actor.FigureIds[0]), token);
        var surge = roll.Action.Choice!.Options!.First(o => o.Id != "finish");
        var cleave = await blue.Apply(Choose(roll, surge.Id), token);
        Assert.Equal("attack.cleave", cleave.Action.Choice?.Kind);
        var resolved = await blue.Apply(Choose(cleave, cleave.Action.Choice!.Options![0].Id), token);
        Assert.Equal(1, resolved.Figures.Single(f => f.Id == a).Damage);
        await blue.Apply(new { type = "activation.end" }, token);
        await red.Apply(new { type = "activation.start", groupId = ally.Id }, token);
        Assert.False((await red.Do(Attack(a, b), token)).Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SpecialActionAndSurgeRestrictionLeavesOrdinaryAttacksAvailable(bool expire)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var room = await Create(http, token, [
            Effect("limit", "card", "p1-card-01", RuleTiming.CommandCardPlay, """
                {"type":"applyCondition","conditionId":"limited","target":{"kind":"adjacent","objectKind":"figure","relation":"enemy"},"duration":{"type":"round"}}
                """) with { Cost = new("action", 1) },
            Effect("score", "card", "p2-card-01", RuleTiming.CommandCardPlay,
                """{"type":"resource","target":"p2","resourceId":"vp-p2","delta":1}""") with { Cost = new("action", 1) },
            Effect("boost", "unit", "p2-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"surge","delta":3}""")
        ], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("limited", "限制", "#334455")
                { PreventSurgeAbilities = true, PreventSpecialActions = true }],
            Cards = demo.Cards.Select(c => c.Id is "p1-card-01" or "p2-card-01"
                ? c with { CommandUser = new(null, null, null) { AdjacentEnemy = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u.Id == "p1-unit-1" ? u with { Health = 20, Defense = [] } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        async Task<object> Play(TableSession player, string seat, GroupView group)
        {
            var zoneId = seat + "-hand";
            var view = await player.Apply(new { type = "card.add", defId = seat + "-card-01", zoneId }, token);
            var cardId = view.Zones.Single(z => z.Id == zoneId).Cards.Single().Id;
            return new { type = "card.playCommands", plays = new[] { new { cardId, figureId = group.FigureIds[0] } } };
        }
        var limit = await Play(red, "p1", actor);
        var score = await Play(blue, "p2", enemy);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        await red.Apply(limit, token);
        await red.Apply(new { type = "activation.end" }, token);
        if (expire)
            await red.Apply(new { type = "round.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        Assert.Equal(expire, (await blue.Do(score, token)).Ok);
        var attack = await blue.Apply(new { type = "attack.declare", attackerFigureId = enemy.FigureIds[0],
            target = new { kind = "figure", id = actor.FigureIds[0] } }, token);
        Assert.Equal(expire, attack.Action.Choice?.Kind == "surge");
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public async Task EnemyGroupCommandTracksOneInstanceUntilLastDefeat(bool chosen, bool anotherMember, bool noTarget)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        static ConditionExpr Matches(string field, object value) => new("compare")
        {
            Ref = field, Operator = "eq", Value = JsonSerializer.SerializeToElement(value)
        };
        var attached = new { @ref = "source.attachedGroup" };
        var room = await Create(http, token, [
            Effect("attach", "card", card, RuleTiming.CommandCardPlay,
                """{"type":"attachCommandToEnemyGroup"}""") with
            {
                Cost = new("action", 1), Conditions = Matches("card.id", new { @ref = "source.card" })
            },
            Effect("bonus", "card", card, RuleTiming.AttackDeclare,
                """{"type":"modifyRoll","roll":"attack","field":"damage","delta":1}""") with
            {
                Mode = "passive", Conditions = Matches("attack.target.groupId", attached)
            },
            Effect("reward", "card", card, RuleTiming.FigureDefeated,
                """{"type":"resource","target":"owner","resourceId":"vp-p1","delta":4}""") with
            {
                Conditions = new("all") { All = [Matches("defeat.groupId", attached), Matches("defeat.lastInGroup", true)] }
            }
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
                { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Dice = demo.Dice.Select(d => d.Id == "strike" ? d with
                { Faces = Enumerable.Repeat(new DieFace(2, 0, 0, 0, 0, 0, null), 6).ToArray() } : d).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Health = 1,
                Figures = anotherMember && u.Id == "p2-unit-1" ? 2 : 1,
                Attack = new("melee", ["strike"]), Defense = [], Surges = [], Cost = 0 }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = noTarget ? actor : await Place(red, "p2", 2, 1, token);
        var other = noTarget ? actor : await Place(red, "p2", 1, 2, token);
        if (anotherMember)
            await red.Apply(new { type = "figure.move", figureId = target.FigureIds[1], x = 3, y = 1 }, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        Assert.False((await red.Do(play, token)).Ok);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (noTarget)
        {
            Assert.Equal("没有可附属的敌方部署组", (await red.Do(play, token)).Error);
            return;
        }
        var request = await red.Apply(play, token);
        Assert.Equal(new[] { target.Id, other.Id }.Order(), request.Action.Choice!.Options!.Select(o => o.Id).Order());
        var bound = chosen ? target.Id : other.Id;
        var played = await red.Apply(Choose(request, bound), token);
        Assert.Equal(1, played.Action.ActionsLeft);
        CardView In(TableView view, string kind) => view.Zones.Single(z => z.Id == "p1-" + kind).Cards.Single(c => c.Id == cardId);
        Assert.Equal(bound, In(played, "play").AttachedToGroupId);
        var result = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        Assert.Equal(chosen ? 1 : 0, Assert.Single(result.Rolls).Modifiers.Damage);
        Assert.True(result.Figures.Single(f => f.Id == target.FigureIds[0]).Defeated);
        var last = chosen && !anotherMember;
        Assert.Equal(last ? 4 : 0, result.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(last ? null : bound, In(result, last ? "discard" : "play").AttachedToGroupId);
        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(bound, In(restored, "play").AttachedToGroupId);
        Assert.Equal(0, restored.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Null(In(undone, "hand").AttachedToGroupId);
        Assert.Equal(2, undone.Action.ActionsLeft);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("inserted")]
    [InlineData("extra")]
    [InlineData("cancel")]
    [InlineData("cancel-first")]
    public async Task DifferentCommandsOpenOneAttackAroundCorner(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string first = "p1-card-01", second = "p1-card-02";
        var effects = new List<EffectDef>();
        foreach (var (card, condition, operation) in new[]
        {
            (first, "stalled", """{"type":"modifyAttackSight","ignoreFigures":true}"""),
            (second, "alert", """{"type":"attackTargetAdjacentToVisibleSpace"}""")
        })
        {
            effects.Add(Effect("apply-" + card, "card", card, RuleTiming.CommandCardPlay,
                $$"""{"type":"applyCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"{{condition}}"}""") with
            {
                Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
            });
            effects.Add(Effect("clear-" + card, "condition", condition, RuleTiming.AttackAfter,
                $$"""{"type":"removeCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"{{condition}}"}"""));
            effects.Add(Effect("sight-" + card, "condition", condition, RuleTiming.AttackTargetCheck, operation)
                with { Mode = "passive" });
        }
        if (mode is "inserted" or "extra")
            effects.Add(Effect("order", "unit", Unit, RuleTiming.ActivationStart, mode == "inserted"
                ? """{"type":"insertAction","actionKind":"attack","target":{"kind":"self"}}"""
                : """{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"ranged"}""") with
            {
                Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            });
        var room = await Create(http, token, [.. effects], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("alert", "警觉", "#ffcc33")],
            Cards = demo.Cards.Select(c => c.Id is first or second ? c with
            {
                Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true,
                    DeclareAttack = c.Id == first ? "ranged" : "any" }
            } : c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Health = 20,
                Attack = new("ranged", ["strike"]), Surges = [], Defense = [] }).ToArray(),
            Maps = demo.Maps.Select(m => m with { Edges = [new("h:0,1", "wall", false), new("h:1,1", "wall", false),
                new("h:2,1", "wall", false), new("h:3,1", "wall", false), new("h:4,1", "wall", false)] }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 0, token);
        await Place(red, "p1", 2, 0, token);
        var target = await Place(blue, "p2", 5, 2, token);
        if (mode is "cancel" or "cancel-first")
            await blue.Apply(new { type = "card.add", defId = "p2-card-02", zoneId = "p2-hand" }, token);
        await red.Apply(new { type = "card.add", defId = first, zoneId = "p1-hand" }, token);
        var added = await red.Apply(new { type = "card.add", defId = second, zoneId = "p1-hand" }, token);
        var hand = added.Zones.Single(z => z.Id == "p1-hand").Cards;
        var a = hand.Single(c => c.DefId == first).Id;
        var b = hand.Single(c => c.DefId == second).Id;
        object Play(params string[] ids) => new { type = "card.playCommands",
            plays = ids.Select(cardId => new { cardId, figureId = actor.FigureIds[0] }).ToArray() };
        Assert.False((await red.Do(Play(a, b), token)).Ok);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode is "inserted" or "extra")
        {
            if (mode == "inserted")
                view = await red.Apply(Choose(view, "attack"), token);
            view = await red.Apply(Choose(view, b), token);
            Assert.Equal(a, Assert.Single(view.Action.Choice!.Options!).Id);
            view = await red.Apply(Choose(view, a), token);
        }
        else
        {
            var figureId = actor.FigureIds[0];
            var options = await red.Commands(token);
            Assert.All(options.Cards, card =>
            {
                Assert.False(card.Playable);
                Assert.Equal(figureId, Assert.Single(card.QueueOnlyFigureIds!));
            });
            var partial = await red.Commands(token, new { cardId = a, figureId });
            Assert.False(partial.CanSubmit);
            Assert.Contains(figureId, partial.Cards.Single(c => c.CardId == b).FigureIds);
            Assert.True((await red.Commands(token, new { cardId = a, figureId }, new { cardId = b, figureId })).CanSubmit);
            Assert.False((await red.Do(Play(a), token)).Ok);
            Assert.False((await red.Do(Play(b), token)).Ok);
            Assert.False((await red.Do(Play(a, a), token)).Ok);
            view = await red.Apply(Play(a, b), token);
            if (mode is "cancel" or "cancel-first")
            {
                var ask = await blue.View(v => v.Seq == view.Seq, token);
                if (mode == "cancel")
                    ask = await blue.Apply(Choose(ask, "@skip"), token);
                view = await blue.Apply(Choose(ask, ask.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
                Assert.Null(view.Action.Choice);
                Assert.Empty(view.Rolls);
            }
            Assert.Equal(mode is "cancel" or "cancel-first" ? 2 : 1, view.Action.ActionsLeft);
        }
        if (mode is not ("cancel" or "cancel-first"))
            Assert.Equal(target.FigureIds[0], Assert.Single(view.Rolls).TargetFigureId);
        Assert.Empty(view.Figures.Single(f => f.Id == actor.FigureIds[0]).Conditions);
        Assert.Equal(mode == "cancel-first" ? 1 : 2, view.Zones.Single(z => z.Id == "p1-discard").Cards.Length);
    }

    [Theory]
    [InlineData("p1", "attack")]
    [InlineData("p2", "attack")]
    [InlineData("p1", "skip")]
    [InlineData("p2", "skip")]
    [InlineData("p1", "pair")]
    [InlineData("p2", "pair")]
    [InlineData("p1", "inserted")]
    [InlineData("p2", "inserted")]
    [InlineData("p1", "ability")]
    [InlineData("p2", "ability")]
    public async Task CommandResumesAfterOpponent(string seat, string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var other = seat == "p1" ? "p2" : "p1";
        var unit = seat + "-unit-1";
        var first = seat + "-card-01";
        var second = seat + "-card-02";
        var effects = new List<EffectDef>
        {
            Effect("respond", "unit", other + "-unit-1", RuleTiming.CommandCardPlay,
                """{"type":"choose","choiceId":"reply","required":false,"prompt":"是否回应？","source":[{"id":"yes","label":"回应"}]}""",
                $$"""
                {"type":"if","condition":{"type":"compare","ref":"choice.reply","operator":"eq","value":"yes"},
                 "then":[{"type":"resource","target":"{{other}}","resourceId":"vp-{{other}}","delta":1}]}
                """),
            Effect("signal", "unit", unit, RuleTiming.EffectActivate,
                """{"type":"removeCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"stalled"}""",
                $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":2}""") with { Mode = "activated" }
        };
        if (mode == "inserted")
            effects.Add(Effect("order", "unit", unit, RuleTiming.ActivationStart,
                """{"type":"insertAction","actionKind":"attackSpecial","target":{"kind":"self"}}"""));
        string[] cards = mode == "pair" ? [first, second] : [first];
        foreach (var card in cards)
        {
            var condition = card == first ? "stalled" : "alert";
            effects.Add(Effect("apply-" + card, "card", card, RuleTiming.CommandCardPlay,
                $$"""{"type":"applyCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"{{condition}}"}""") with
            {
                Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
            });
            effects.Add(Effect("clear-" + card, "condition", condition, RuleTiming.AttackAfter,
                $$"""{"type":"removeCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"{{condition}}"}"""));
        }
        var room = await Create(http, token, [.. effects], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("alert", "警觉", "#ffcc33")],
            Cards = demo.Cards.Select(c => cards.Contains(c.Id) ? c with
            {
                CommandUser = new(null, null, null) { AnyFigure = true,
                    DeclareAttack = mode == "ability" ? null : "ranged",
                    DeclareAbility = mode == "ability" ? "signal" : null }
            } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Health = 20,
                Attack = new("ranged", ["strike"]), Surges = [], Defense = [] }).ToArray()
        });
        await using var player = new TableSession(app);
        await using var opponent = new TableSession(app);
        await player.Join(room, "甲", seat, token);
        await opponent.Join(room, "乙", other, token);
        var actor = await Place(player, seat, 1, 1, token);
        var target = await Place(opponent, other, 3, 1, token);
        await player.Apply(new { type = "initiative.set", seat }, token);
        var hand = seat + "-hand";
        foreach (var card in cards)
            await player.Apply(new { type = "card.add", defId = card, zoneId = hand }, token);
        var view = await player.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var plays = view.Zones.Single(z => z.Id == hand).Cards.Select(c =>
            new { cardId = c.Id, figureId = actor.FigureIds[0] }).ToArray();
        if (mode == "inserted")
        {
            view = await player.Apply(Choose(view, "attack"), token);
            view = await player.Apply(Choose(view, Assert.Single(plays).cardId), token);
        }
        else
            view = await player.Apply(new { type = "card.playCommands", plays }, token);
        view = await opponent.View(v => v.Seq == view.Seq && v.Action.Choice?.Id is not null, token);
        foreach (var _ in cards)
        {
            Assert.Equal("是否回应？", view.Action.Choice!.Prompt);
            view = await opponent.Apply(Choose(view, mode == "skip" ? "@skip" : "yes"), token);
        }
        if (mode != "ability")
        {
            Assert.NotNull(view.Action.Choice?.Attack);
            view = await player.View(v => v.Seq == view.Seq && v.Action.Choice?.Kind == "attack.confirm", token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(cards.Length, view.Zones.Single(z => z.Id == seat + "-discard").Cards.Length);
        Assert.Equal(mode == "skip" ? 0 : cards.Length, view.Trackers.Single(t => t.Id == "vp-" + other).Value);
        if (mode == "ability")
            Assert.Equal(2, view.Trackers.Single(t => t.Id == "vp-" + seat).Value);
        else
        {
            var roll = Assert.Single(view.Rolls);
            Assert.Equal(actor.FigureIds[0], roll.AttackerFigureId);
            Assert.Equal(target.FigureIds[0], roll.TargetFigureId);
        }
        Assert.Empty(view.Figures.Single(f => f.Id == actor.FigureIds[0]).Conditions);
    }

    [Theory]
    [InlineData("attack")]
    [InlineData("wrongType")]
    [InlineData("inserted")]
    [InlineData("extra")]
    [InlineData("ability")]
    public async Task DeclarationCommandStartsOnlyItsMatchingAction(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var effects = new List<EffectDef>
        {
            Effect("enabler", "card", card, RuleTiming.CommandCardPlay,
                """{"type":"applyCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"stalled"}""") with
            {
                Conditions = new("compare") { Ref = "card.id", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.card" }) }
            },
            Effect("clear", "condition", "stalled", RuleTiming.AttackAfter,
                """{"type":"removeCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"stalled"}"""),
            Effect("sight", "condition", "stalled", RuleTiming.AttackTargetCheck,
                """{"type":"modifyAttackSight","ignoreFigures":true}""") with { Mode = "passive" },
            Effect("signal", "unit", Unit, RuleTiming.EffectActivate,
                """{"type":"removeCondition","target":{"kind":"self","objectKind":"figure"},"conditionId":"stalled"}""",
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":2}""") with { Mode = "activated" }
        };
        if (mode is "inserted" or "extra")
            effects.Add(Effect("order", "unit", Unit, RuleTiming.ActivationStart, mode == "inserted"
                ? """{"type":"insertAction","actionKind":"attack","target":{"kind":"self"}}"""
                : """{"type":"extraAttack","attacker":{"kind":"self"},"weapon":"ranged"}""") with
            {
                Conditions = new("compare") { Ref = "activation.figure", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
            });
        var room = await Create(http, token, [.. effects], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
            {
                CommandUser = new(null, null, null) { AnyFigure = true,
                    DeclareAttack = mode == "ability" ? null : mode == "wrongType" ? "melee" : "ranged",
                    DeclareAbility = mode == "ability" ? "signal" : null }
            } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Health = 20,
                Attack = new("ranged", ["strike"]), Surges = [], Defense = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p1", 2, 1, token);
        var target = await Place(red, "p2", 3, 1, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        Assert.False((await red.Do(play, token)).Ok);
        var view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        if (mode == "wrongType")
        {
            Assert.False((await red.Do(play, token)).Ok);
            return;
        }
        if (mode == "inserted")
            view = await red.Apply(Choose(view, "attack"), token);
        view = await red.Apply(mode is "inserted" or "extra" ? Choose(view, cardId) : play, token);
        if (mode == "ability")
            Assert.Equal(2, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        else
        {
            var roll = Assert.Single(view.Rolls);
            Assert.Equal(actor.FigureIds[0], roll.AttackerFigureId);
            Assert.Equal(target.FigureIds[0], roll.TargetFigureId);
        }
        Assert.DoesNotContain("stalled", view.Figures.Single(f => f.Id == actor.FigureIds[0]).Conditions);
    }

    [Fact]
    public async Task CommandAttachesToActingGroupAndExhaustsForOneAttack()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var sight = Effect("scope", "card", card, RuleTiming.AttackTargeting,
            """{"type":"modifyAttackSight","ignoreFigures":true}""",
            """{"type":"exhaust","card":"source.card"}""") with
        {
            Source = new("card", card) { GroupAttachment = "attached" }, Mode = "activated"
        };
        var room = await Create(http, token, [sight], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with
            {
                CommandAttachToUserGroup = true,
                CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true }
            } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Size = new(1, 1), Figures = 1, Health = 20,
                Attack = new("ranged", ["strike"]), Surges = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var other = await Place(red, "p1", 2, 1, token);
        var target = await Place(red, "p2", 3, 1, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        object Play(GroupView group) => new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = group.FigureIds[0] } } };
        CardView Attached(TableView view) => view.Zones.Single(z => z.Id == "p1-play").Cards.Single(c => c.Id == cardId);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var attack = new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } };
        Assert.False((await red.Do(attack, token)).Ok);
        Assert.False((await red.Do(Play(other), token)).Ok);
        var played = await red.Apply(Play(actor), token);
        Assert.Equal(actor.Id, Attached(played).AttachedToGroupId);
        var choose = await red.Apply(attack, token);
        var result = await red.Apply(Choose(choose, "activate"), token);
        Assert.True(Attached(result).Exhausted);
        Assert.True(Assert.Single(result.Rolls).Applied);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.False(Attached(undo).Exhausted);
        Assert.Empty(undo.Rolls);
        var restored = await red.Apply(new { type = "undo" }, token);
        Assert.Null(restored.Zones.Single(z => z.Id == "p1-hand").Cards.Single().AttachedToGroupId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DefenseResultRemovalKeepsDiceAndFixedBonuses(int defense)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var response = Effect("ignore", "card", card, RuleTiming.AttackBeforeSurges,
            """{"type":"removeDefenseDieResult"}""") with
        {
            Source = new("card", card) { CommandResponse = "attacker" },
            Conditions = new("compare") { Ref = "attack.remainingDefenseDice", Operator = "gt", Value = JsonSerializer.SerializeToElement(0) }
        };
        var room = await Create(http, token, [response,
            Effect("cover", "unit", "p2-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""")
        ], demo => demo with
        {
            Dice = [.. demo.Dice, new("heavy", "护盾", "#444444", "defense",
                Enumerable.Repeat(new DieFace(0, 0, 0, 2, 1, 0, null), 6).ToArray())],
            Units = demo.Units.Select(u => u.Id == "p1-unit-1" ? u with { Surges = [] }
                : u.Id == "p2-unit-1" ? u with { Health = 20, Defense = Enumerable.Repeat("heavy", defense).ToArray() } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var target = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = target.FigureIds[0] } }, token);
        if (defense > 0)
        {
            view = await red.Apply(Choose(view, "play"), token);
            var options = view.Action.Choice!.Options!;
            Assert.Equal(defense, options.Length);
            view = await red.Apply(Choose(view, options[^1].Id), token);
        }
        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.True(roll.Applied);
        Assert.Equal(defense, roll.Dice.Count(d => d.Pool == "defense"));
        var marked = roll.Dice.Select(d => d.ResultRemoved).ToArray();
        Assert.Equal(defense > 0 ? 1 : 0, marked.Count(value => value));
        if (defense > 0)
            Assert.True(roll.Dice.Last(d => d.Pool == "defense").ResultRemoved);
        await using var opponent = new TableSession(app);
        var history = await opponent.Join(room, "蓝方", "p2", token);
        Assert.Equal(marked, Assert.Single(history.Rolls).Dice.Select(d => d.ResultRemoved));
        Assert.Equal(1 + 2 * Math.Max(0, defense - 1), roll.Tally!.Block);
        Assert.Equal(Math.Max(0, defense - 1), roll.Tally.Evade);
        Assert.Equal(defense == 0, view.Zones.Single(z => z.Id == "p1-hand").Cards.Length == 1);
    }

    [Theory]
    [InlineData(2, 1, false)]
    [InlineData(3, 2, true)]
    [InlineData(0, 1, false)]
    [InlineData(2, 2, false)]
    [InlineData(3, 1, false, true, false)]
    [InlineData(3, 1, false, false, true)]
    public async Task AttackSeriesUsesBasePoolAndPaysOnce(int count, int distance, bool reach,
        bool choice = false, bool lethal = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, [
            Effect("series", "card", card, RuleTiming.CommandCardPlay, """
                {"type":"extraAttack","attacker":{"kind":"self","objectKind":"figure"},"requireCandidate":true,
                 "attackModifiers":{"damage":1},"perAttackDie":true,"attack":{"type":"melee","dice":["strike"]}}
                """) with { Cost = new("action", 1) { CountsAsAttack = true } }
        ], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id switch
            {
                Unit => u with { Attack = new(reach ? "melee" : "ranged", Enumerable.Repeat("aim", choice ? 1 : count).ToArray())
                    { Reach = reach ? 2 : null,
                      DiceChoice = choice ? new(count, new() { ["aim"] = count }) : null }, Surges = [] },
                "p2-unit-1" => u with { Defense = [], Health = lethal ? 1 : 30 },
                _ => u
            }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p2", 1 + distance, 1, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        if (count == 0 || distance > 1 && !reach)
        {
            var rejected = await red.Do(play, token);
            Assert.False(rejected.Ok);
            Assert.Equal("当前没有可用的攻击或合法目标", rejected.Error);
            return;
        }
        var view = await red.Apply(play, token);
        for (var i = 0; i < count && view.Action.Choice is { Kind: "attack.target" } target; i++)
            view = await red.Apply(Choose(view, target.Options![0].Id), token);
        Assert.Null(view.Action.Choice);
        Assert.Equal(lethal ? 1 : count, view.Rolls.Count);
        Assert.Equal(lethal, view.Figures.Single(f => f.Id == view.Rolls[0].Target!.Id).Defeated);
        Assert.All(view.Rolls, roll => Assert.Equal("strike", Assert.Single(roll.Dice, d => d.Pool == "attack").DieId));
        Assert.Equal(start.Action.ActionsLeft - 1, view.Action.ActionsLeft);
        Assert.DoesNotContain(view.Action.Available, a => a.Type == "attack" && a.Enabled);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Equal(start.Action.ActionsLeft, undo.Action.ActionsLeft);
        Assert.Equal(cardId, Assert.Single(undo.Zones.Single(z => z.Id == "p1-hand").Cards).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TemporaryAttackCanSuppressOnlyTheAttacker(bool limited)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var room = await Create(http, token, [
            Effect("alternate", "card", card, RuleTiming.CommandCardPlay, $$"""
                {"type":"extraAttack","attacker":{"kind":"self","objectKind":"figure"},"requireCandidate":true,
                 "attack":{"type":"ranged","dice":["aim","strike"]},
                 "attackModifiers":{"surge":1,"suppressAttackerAbilities":{{(limited ? "true" : "false")}}} }
                """) with { Cost = new("action", 1) { CountsAsAttack = true } },
            Effect("boost", "unit", "p1-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"damage","delta":2}"""),
            Effect("cover", "unit", "p2-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"block","delta":1}""")
        ], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id == "p2-unit-1" ? u with { Defense = [], Health = 20 } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id == card
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(red, "p2", 2, 1, token);
        var hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        hand = await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        var cardId = hand.Zones.Single(z => z.Id == "p1-hand").Cards[0].Id;
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "card.playCommands",
            plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } }, token);
        if (view.Action.Choice is { Kind: "attack.target" } target)
            view = await red.Apply(Choose(view, target.Options![0].Id), token);
        if (!limited)
        {
            Assert.Equal("surge", view.Action.Choice?.Kind);
            view = await red.Apply(Choose(view, "finish"), token);
        }
        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        Assert.Equal(limited ? 0 : 2, roll.Modifiers.Damage);
        Assert.Equal(1, roll.Modifiers.Block);
        Assert.True(roll.Tally!.NetSurge > 0);
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.DoesNotContain(view.Action.Available, a => a.Type == "attack" && a.Enabled);
        var next = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        Assert.False((await red.Do(new { type = "card.playCommands",
            plays = new[] { new { cardId = next, figureId = actor.FigureIds[0] } } }, token)).Ok);
    }

    [Theory]
    [InlineData("attack")]
    [InlineData("defense")]
    [InlineData("ordinary")]
    [InlineData("pass")]
    [InlineData("removed")]
    public async Task ReplacementFaceBelongsOnlyToTheReplacingFigure(string scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01", counter = "p2-card-01";
        var defending = scenario is "defense" or "removed";
        var pool = defending ? "defense" : "attack";
        var replacement = new DieDef("extra", "备用骰", "gray", pool, Enumerable.Range(0, 6)
            .Select(i => defending ? new DieFace(0, 0, 0, i % 3, 0, 0, null)
                : new DieFace(i % 3, 0, 5, 0, 0, 0, null)).ToArray());
        var room = await Create(http, token, [
            Effect("change", "card", card, RuleTiming.DiceReroll, """{"type":"chooseReplacementFace"}""") with
                { Source = new("card", card) { CommandResponse = "support" } },
            Effect("remove", "card", counter, RuleTiming.DiceReroll, """{"type":"removeRerolledResult"}""") with
                { Source = new("card", counter) { CommandResponse = "support" } },
            Effect("retry", "unit", Unit, RuleTiming.AttackRoll,
                $$"""{"type":"rerollDie","pool":"{{pool}}","count":1,"choose":"required"}""")
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id is card or counter
                ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 20, Surges = [], CanReplaceRerollDie = true,
                Attack = new("ranged", ["aim"]), Defense = ["guard"] }).ToArray(),
            Dice = [.. demo.Dice.Select(d => d with { Faces = Enumerable.Repeat(d.Pool == "defense"
                ? new DieFace(0, 0, 0, 0, 0, 0, null) : new DieFace(2, 0, 5, 0, 0, 0, null), 6).ToArray() }), replacement]
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var user = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        if (scenario == "removed")
            await blue.Apply(new { type = "card.add", defId = counter, zoneId = "p2-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = user.Id }, token);
        if (defending)
        {
            await red.Apply(new { type = "activation.end" }, token);
            await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        }
        var actor = defending ? blue : red;
        var view = await actor.Apply(new { type = "attack.declare", attackerFigureId = (defending ? enemy : user).FigureIds[0],
            target = new { kind = "figure", id = (defending ? user : enemy).FigureIds[0] } }, token);
        if (defending)
            view = await red.View(v => v.Action.Choice?.Options is not null, token);
        var index = defending ? 1 : 0;
        view = await red.Apply(Choose(view, scenario == "ordinary" ? "0" : $"{index}:extra"), token);
        var rolled = Assert.Single(view.Rolls).Dice[index];
        Assert.True(rolled.Rerolled);
        if (scenario == "removed")
        {
            Assert.Null(view.Action.Choice!.Options);
            var remove = await blue.View(v => v.Action.Choice?.Options is not null, token);
            view = await blue.Apply(Choose(remove, enemy.FigureIds[0]), token);
            Assert.True(Assert.Single(view.Rolls).Dice[index].ResultRemoved);
        }
        else if (scenario != "ordinary")
        {
            Assert.Equal("extra", rolled.DieId);
            view = await red.Apply(Choose(view, user.FigureIds[0]), token);
            var faces = view.Action.Choice!.Options!.Where(o => o.Id != "@skip").Select(o => int.Parse(o.Id)).ToArray();
            Assert.Equal(2, faces.Length);
            Assert.All(faces, i => Assert.NotEqual(replacement.Faces[rolled.Face], replacement.Faces[i]));
            view = await red.Apply(Choose(view, scenario == "pass" ? "@skip" : faces[0].ToString()), token);
            var final = Assert.Single(view.Rolls);
            var chosen = scenario == "pass" ? rolled.Face : faces[0];
            Assert.Equal(rolled with { Face = chosen }, final.Dice[index]);
            Assert.Equal(chosen % 3, defending ? final.Tally!.Block : final.Tally!.Damage);
        }
        Assert.Null(view.Action.Choice);
        Assert.True(Assert.Single(view.Rolls).Applied);
        Assert.Equal(scenario is "ordinary" or "removed", view.Zones.Single(z => z.Id == "p1-discard").Cards.Length == 0);
        var undo = await actor.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p1-discard").Cards);
    }

    [Theory]
    [InlineData(false, "opponentRerolls")]
    [InlineData(true, "opponentRerolls")]
    [InlineData(true, "rolledByOwner")]
    [InlineData(true, "all")]
    public async Task ForcedRerollSeparatesDieSelectionFromReplacementAndResponse(bool replace, string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var room = await Create(http, token, [
            Effect("response", "card", card, RuleTiming.DiceReroll, """{"type":"removeRerolledResult"}""") with
                { Source = new("card", card) { CommandResponse = "support" } },
            Effect("retry", "unit", "p2-unit-1", RuleTiming.AttackRoll,
                mode == "all" ? """{"type":"rerollDie","pool":"attack","count":2,"rolledByOwner":true}""" :
                $$"""{"type":"rerollDie","pool":"attack","count":1,"choose":"required","{{mode}}":true}""")
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 20, Surges = [], CanReplaceRerollDie = replace,
                Attack = new("ranged", ["aim", "aim"]) }).ToArray(),
            Dice = [.. demo.Dice, new DieDef("extra", "备用骰", "gray", "attack",
                Enumerable.Repeat(new DieFace(1, 0, 4, 0, 0, 0, null), 6).ToArray())]
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var user = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand" }, token);
        await red.Apply(new { type = "activation.start", groupId = user.Id }, token);
        var attack = await red.Apply(new { type = "attack.declare", attackerFigureId = user.FigureIds[0],
            target = new { kind = "figure", id = enemy.FigureIds[0] } }, token);
        var view = await blue.View(v => v.Seq == attack.Seq, token);
        TableView? first = null;
        if (mode == "all")
        {
            Assert.Null(view.Action.Choice!.Options);
            first = await red.Apply(Choose(attack, "0"), token);
            Assert.DoesNotContain(Assert.Single(first.Rolls).Dice, die => die.Rerolled);
            view = await blue.View(v => v.Seq == first.Seq, token);
        }
        else
        {
            Assert.Null(attack.Action.Choice!.Options);
            Assert.Equal(["0", "1"], view.Action.Choice!.Options!.Select(o => o.Id));
            view = await blue.Apply(Choose(view, "1"), token);
        }
        if (replace)
        {
            Assert.Null(view.Action.Choice!.Options);
            var prompt = first ?? await red.View(v => v.Seq == view.Seq, token);
            Assert.All(prompt.Action.Choice!.Options!, o => Assert.StartsWith("1", o.Id));
            var changed = await red.Apply(Choose(prompt, "1:extra"), token);
            view = await blue.View(v => v.Seq == changed.Seq, token);
        }
        var resolved = await blue.Apply(Choose(view, enemy.FigureIds[0]), token);
        if (mode == "all")
            resolved = await blue.Apply(Choose(resolved, "1"), token);
        var dice = Assert.Single(resolved.Rolls).Dice;
        Assert.Equal(mode == "all", dice[0].Rerolled);
        Assert.True(dice[1].Rerolled);
        Assert.Equal(replace ? "extra" : "aim", dice[1].DieId);
        Assert.True(dice[1].ResultRemoved);
        Assert.Empty((await red.Apply(new { type = "undo" }, token)).Rolls);
    }

    [Theory]
    [InlineData("attack")]
    [InlineData("skip")]
    [InlineData("public")]
    [InlineData("private")]
    public async Task OnlyOpponentCanRemoveOneResultFromCurrentReroll(string scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var attack = scenario is "attack" or "skip";
        var pool = attack ? "attack" : "free";
        List<EffectDef> effects = [
            Effect("response", "card", card, RuleTiming.DiceReroll, """{"type":"removeRerolledResult"}""") with
                { Source = new("card", card) { CommandResponse = "support" } },
            Effect("retry", "unit", Unit, attack ? RuleTiming.AttackRoll : RuleTiming.DiceRoll,
                $$"""{"type":"rerollDie","pool":"{{pool}}","count":2,"choose":"required"}""")
        ];
        if (attack)
            effects.Add(Effect("boost", "unit", Unit, RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"damage","delta":1}"""));
        else
            effects.Add(Effect("practice", "unit", Unit, RuleTiming.ActivationStart,
                $$"""{"type":"roll","roller":"source.figure","dice":["aim","aim"],"storeAs":"result","visibility":"{{(scenario == "private" ? "p1" : "all")}}"}""",
                """{"type":"resource","resourceId":"vp-p1","target":"p1","delta":{"ref":"result.damage"}}"""));
        var room = await Create(http, token, [.. effects], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == card ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 20, Surges = [], Attack = new("ranged", ["aim", "aim"]) }).ToArray(),
            Dice = demo.Dice.Select(d => d with { Faces = Enumerable.Repeat(d.Pool == "defense"
                ? new DieFace(0, 0, 0, 0, 0, 0, null) : new DieFace(2, 0, 5, 0, 0, 0, null), 6).ToArray() }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var user = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand" }, token);
        var view = await red.Apply(new { type = "activation.start", groupId = user.Id }, token);
        if (attack)
            view = await red.Apply(new { type = "attack.declare", attackerFigureId = user.FigureIds[0],
                target = new { kind = "figure", id = enemy.FigureIds[0] } }, token);
        view = await red.Apply(Choose(view, "0"), token);
        if (!attack)
        {
            Assert.DoesNotContain(Assert.Single(view.Rolls).Dice, die => die.Rerolled);
            view = await red.Apply(Choose(view, "1"), token);
        }
        if (scenario != "private")
        {
            Assert.Null(view.Action.Choice!.Options);
            var prompt = await blue.View(v => v.Action.Choice?.Options is not null, token);
            var resolved = await blue.Apply(Choose(prompt, scenario == "skip" ? "@skip" : enemy.FigureIds[0]), token);
            if (scenario != "skip")
            {
                Assert.Equal(2, resolved.Action.Choice!.Options!.Length);
                resolved = await blue.Apply(Choose(resolved, "1"), token);
            }
            view = resolved;
        }
        Assert.Null(view.Action.Choice);
        var roll = Assert.Single(view.Rolls);
        var removed = scenario is "attack" or "public";
        Assert.Equal(2, roll.Dice.Count(d => d.Rerolled));
        Assert.Equal(removed, roll.Dice[1].ResultRemoved);
        Assert.False(roll.Dice[0].ResultRemoved);
        if (attack)
        {
            Assert.True(roll.Applied);
            Assert.Equal(removed ? 3 : 5, roll.Tally!.Damage);
        }
        else
            Assert.Equal(removed ? 2 : 4, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Empty(undo.Zones.Single(z => z.Id == "p2-discard").Cards);
    }

    [Theory]
    [InlineData("action")]
    [InlineData("attacker")]
    [InlineData("defender")]
    public async Task CommandActionAndRerollResponsesAreExclusive(string use)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string id = "p1-card-01";
        EffectDef Response(string role, string pool) => Effect(role, "card", id, RuleTiming.AttackRoll, $$"""
            {"type":"rerollDie","pool":"{{pool}}","count":1,"choose":"required"}
            """) with { Source = new("card", id) { CommandResponse = role } };
        var room = await Create(http, token, [
            Response("attacker", "attack"), Response("defender", "defense"),
            Effect("score", "card", id, RuleTiming.CommandCardPlay,
                """{"type":"resource","target":"p1","resourceId":"vp-p1","delta":1}""") with
                { Source = new("card", id) { CommandAction = true }, Cost = new("action", 1) }
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id == id ? c with { CommandUser = new(null, null, null) { AnyFigure = true } } : c).ToArray(),
            Units = demo.Units.Select(u => u with { Health = 20, Surges = [] }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var user = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        var view = await red.Apply(new { type = "card.add", defId = id, zoneId = "p1-hand" }, token);
        var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = user.FigureIds[0] } } };
        Assert.False(Assert.Single((await red.Commands(token)).Cards).Playable);
        Assert.False((await red.Do(play, token)).Ok);
        var defending = use == "defender";
        var actor = defending ? blue : red;
        var from = defending ? enemy : user;
        var to = defending ? user : enemy;
        if (defending)
        {
            await red.Apply(new { type = "activation.start", groupId = user.Id }, token);
            await red.Apply(new { type = "activation.end" }, token);
        }
        await actor.Apply(new { type = "activation.start", groupId = from.Id }, token);
        if (use == "action")
        {
            Assert.Contains(user.FigureIds[0], Assert.Single((await red.Commands(token)).Cards).FigureIds);
            view = await red.Apply(play, token);
            Assert.Equal(1, view.Action.ActionsLeft);
            Assert.Empty(view.Rolls);
        }
        else
        {
            view = await actor.Apply(new { type = "attack.declare", attackerFigureId = from.FigureIds[0],
                target = new { kind = "figure", id = to.FigureIds[0] } }, token);
            if (defending)
                view = await red.View(v => v.Action.Choice?.Options is not null, token);
            view = await red.Apply(Choose(view, "play"), token);
            if (view.Action.Choice is { Options: { } options })
                view = await red.Apply(Choose(view, options[0].Id), token);
            var roll = Assert.Single(view.Rolls);
            Assert.True(roll.Applied);
            Assert.Equal(defending ? "defense" : "attack", Assert.Single(roll.Dice, d => d.Rerolled).Pool);
        }
        Assert.Equal(use == "action" ? 1 : 0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(cardId, Assert.Single(view.Zones.Single(z => z.Id == "p1-discard").Cards).Id);
    }

    [Theory]
    [InlineData("draw")]
    [InlineData("skip")]
    [InlineData("blocked")]
    [InlineData("other")]
    [InlineData("cancel")]
    public async Task CommandRedrawUsesMovementAndReturnsTheDiscardedInstance(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var effects = new List<EffectDef>
        {
            Effect("use", "card", card, RuleTiming.CommandCardPlay,
                """{"type":"applyCondition","conditionId":"alert","target":{"kind":"self"}}""")
                with { Cost = new() { MovementPoints = 2 } },
            Effect("recover", "card", card, RuleTiming.FigureDefeated,
                """{"type":"redrawSourceCommand"}""") with
                { Source = new("card", card) { CommandRedrawOnDefeat = ["scout", "guard"] } },
            Effect("draw", "card", card, RuleTiming.CardDraw,
                """{"type":"resource","target":"owner","resourceId":"vp-p1","delta":1}""")
        };
        if (mode == "blocked")
            effects.Add(Effect("block", "unit", Unit, RuleTiming.ActivationStart, """{"type":"preventCommandDraw"}"""));
        var room = await Create(http, token, effects.ToArray(), demo =>
        {
            var configured = NestedAttackPackage(demo, redHealth: 1);
            return configured with
            {
                Conditions = [.. demo.Conditions, new("alert", "警戒", "#8866aa")],
                Cards = demo.Cards.Select(c => c.Id == card ? c with { Cost = 0,
                    CommandUser = new(null, null, null) { AnyFigure = true, DuringActivation = true } }
                    : c.Id == "p2-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) } : c).ToArray(),
                Units = configured.Units.Select(u => u with { Speed = 4, Figures = 1,
                    Attack = new("melee", ["strike"]), Surges = [], Tags = mode == "other" ? ["heavy"] : ["guard"] }).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(blue, "p2", 2, 1, token);
        var figureId = actor.FigureIds[0];
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        static CardView[] Cards(TableView v, string zone) => v.Zones.Single(z => z.Id == "p1-" + zone).Cards;
        var added = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = card }, token);
        var cardId = Assert.Single(Cards(added, "hand")).Id;
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } };
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var unavailable = Assert.Single((await red.Commands(token)).Cards);
        Assert.False(unavailable.Playable);
        Assert.Equal("打这张牌还差2移动点", unavailable.Reason);
        Assert.Contains("移动点", (await red.Do(play, token)).Error);
        var move = await red.Apply(new { type = "action.move" }, token);
        Assert.Contains(figureId, Assert.Single((await red.Commands(token)).Cards).FigureIds);
        var view = await red.Apply(play, token);
        if (mode == "cancel")
        {
            var ask = await blue.View(v => v.Seq == view.Seq, token);
            var cancel = await blue.Apply(Choose(ask, ask.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
            view = await red.View(v => v.Seq == cancel.Seq, token);
        }
        Assert.Equal(move.Action.MovementPoints - (mode == "cancel" ? 0 : 2), view.Action.MovementPoints);
        Assert.Equal(move.Action.ActionsLeft, view.Action.ActionsLeft);
        Assert.Equal(mode != "cancel", view.Figures.Single(f => f.Id == figureId).Conditions.Contains("alert"));
        Assert.Equal(cardId, Assert.Single(Cards(view, "discard")).Id);
        await red.Apply(new { type = "activation.end" }, token);
        await blue.Apply(new { type = "activation.start", groupId = enemy.Id }, token);
        var attack = await blue.Apply(new { type = "attack.declare", attackerFigureId = enemy.FigureIds[0],
            target = new { kind = "figure", id = figureId } }, token);
        var draw = mode is "draw" or "cancel";
        if (draw || mode == "skip")
        {
            Assert.Null(attack.Action.Choice!.Options);
            var ask = await red.View(v => v.Seq == attack.Seq, token);
            view = await red.Apply(Choose(ask, draw ? "draw" : "@skip"), token);
            attack = await blue.View(v => v.Seq == view.Seq, token);
        }
        Assert.Null(attack.Action.Choice);
        Assert.True(attack.Figures.Single(f => f.Id == figureId).Defeated);
        if (draw)
        {
            Assert.Equal(cardId, Assert.Single(Cards(view, "hand")).Id);
            Assert.Empty(Cards(attack, "discard"));
            // 对手看不到牌面，但张数要对。
            Assert.Null(Assert.Single(Cards(attack, "hand")).DefId);
        }
        else
            Assert.Equal(cardId, Assert.Single(Cards(attack, "discard")).Id);
        Assert.Equal(draw ? 1 : 0, attack.Trackers.Single(t => t.Id == "vp-p1").Value);
        var undo = await blue.Apply(new { type = "undo" }, token);
        Assert.Equal(cardId, Assert.Single(Cards(undo, "discard")).Id);
        Assert.False(undo.Figures.Single(f => f.Id == figureId).Defeated);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscardedCommandGrantsOnlyMatchingAttackersAChanceToRedrawIt(bool eligible)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string id = "p1-card-01";
        var room = await Create(http, token, [
            Effect("recover", "card", id, RuleTiming.AttackSurgeResolve,
                """{"type":"redrawSourceCommand"}""") with { Mode = "activated", NameZh = "回收",
                Source = new("card", id) { CommandDiscardFor = "scout" }, Cost = new("surge", 1) },
            Effect("boost", "unit", "p1-unit-1", RuleTiming.AttackRoll,
                """{"type":"modifyRoll","roll":"current","field":"surge","delta":2}""")
        ], demo => demo with
        {
            Units = demo.Units.Select(u => u.Id == "p1-unit-1" ? u with { Tags = eligible ? ["scout"] : [], Surges = [] }
                : u.Id == "p2-unit-1" ? u with { Health = 20, Defense = [] } : u).ToArray()
        });
        await using var red = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var enemy = await Place(red, "p2", 2, 1, token);
        var view = await red.Apply(new { type = "card.add", defId = id, zoneId = "p1-hand" }, token);
        var cardId = view.Zones.Single(z => z.Id == "p1-hand").Cards.Single().Id;
        await red.Apply(new { type = "card.playCommands", plays = new[] { new { cardId } } }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = enemy.FigureIds[0] } }, token);
        if (eligible)
        {
            var option = Assert.Single(view.Action.Choice!.Options!, o => o.Label.Contains("回收"));
            view = await red.Apply(Choose(view, option.Id), token);
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(eligible ? 1 : 0, Assert.Single(view.Rolls).Modifiers.SurgeSpent);
        var zone = eligible ? "p1-hand" : "p1-discard";
        Assert.Equal(cardId, Assert.Single(view.Zones.Single(z => z.Id == zone).Cards).Id);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cardId, Assert.Single(undo.Zones.Single(z => z.Id == "p1-discard").Cards).Id);
    }

    private static EffectDef Effect(string id, string kind, string source, string timing, params string[] operations) =>
        new(id, 1, new(kind, source), "triggered", [timing],
            operations.Select(operation => JsonSerializer.Deserialize<EffectOp>(operation, Database.Json)!).ToArray());

    private static string EffectLogText(string text) =>
        text.Split("生效，", 2).Last().Split('。', 2)[0];

    private static EffectDef Reward(string id, string kind, string source, string seat, string label) =>
        Effect(id, kind, source, RuleTiming.ActivationStart,
            $$"""{"type":"resource","target":"{{seat}}","resourceId":"vp-{{seat}}","delta":1}""") with { LogZh = label };

    [Theory]
    [InlineData("single")]
    [InlineData("multiple")]
    [InlineData("miss")]
    [InlineData("empty")]
    [InlineData("blocked")]
    [InlineData("isolated")]
    public async Task SearchCommandByAllyRevealsOnlyDrawnNameAndUndoes(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string source = "p1-card-01", name = "轻步兵";
        var effects = new List<EffectDef>
        {
            Effect("search", "card", source, RuleTiming.CommandCardPlay,
                """{"type":"searchCommandByFigureName"}""") with { Cost = new("action", 1) },
            Effect("draw", "card", "p1-card-02", RuleTiming.CardDraw,
                """{"type":"resource","target":"owner","resourceId":"vp-p1","delta":1}""")
        };
        if (mode == "blocked")
            effects.Add(Effect("block", "unit", Unit, RuleTiming.ActivationStart, """{"type":"preventCommandDraw"}"""));
        var room = await Create(http, token, effects.ToArray(), demo => demo with
        {
            Units = demo.Units.Select(u => u.Id == Unit ? u with { PrintedName = name, Figures = 1 } : u).ToArray(),
            Cards = demo.Cards.Select(c => c.Id switch
            {
                source => c with { CommandUser = new(null, null, null) { AnyFigure = true } },
                "p1-card-02" => c with { NameZh = "演习甲", CommandUser = new(name, null, null) },
                "p1-card-03" => c with { NameZh = "演习乙", CommandUser = new(name, null, null) },
                "p1-card-04" => c with { NameZh = "演习丙", CommandUser = new(null, null, [name]) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var ally = await Place(red, "p1", mode == "isolated" ? 5 : 2, 1, token);
        await Place(blue, "p2", 1, 2, token);
        var extra = mode == "multiple" ? await Place(red, "p1", 2, 2, token) : null;
        static ZoneView Zone(TableView v, string kind) => v.Zones.Single(z => z.Id == "p1-" + kind);
        var before = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = source }, token);
        var cardId = Zone(before, "hand").Cards.Single().Id;
        if (mode != "empty")
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-04" }, token);
        if (mode is not ("empty" or "miss"))
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-02" }, token);
        if (extra is not null)
            await red.Apply(new { type = "card.add", zoneId = "p1-deck", defId = "p1-card-03" }, token);
        var start = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        var option = Assert.Single((await red.Commands(token)).Cards);
        Assert.Equal(mode != "isolated", option.FigureIds.Contains(actor.FigureIds[0]));
        if (mode == "isolated")
            Assert.Equal("没有相邻的友方棋子", option.Reason);
        if (mode == "isolated")
        {
            Assert.Equal("没有相邻的友方棋子", (await red.Do(play, token)).Error);
            return;
        }
        var view = await red.Apply(play, token);
        if (extra is not null)
        {
            Assert.Equal(new[] { ally.FigureIds[0], extra.FigureIds[0] }.Order(),
                view.Action.Choice!.Options!.Select(o => o.Id).Order());
            view = await red.Apply(Choose(view, extra.FigureIds[0]), token);
            var options = view.Action.Choice!.Options!;
            Assert.Equal(2, options.Length);
            var hidden = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Null(hidden.Action.Choice!.Options);
            view = await red.Apply(Choose(view, options.Single(o => o.Label.Contains("演习甲")).Id), token);
        }
        var drew = mode is "single" or "multiple";
        Assert.Null(view.Action.Choice);
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.Equal(drew ? 1 : 0, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(Zone(start, "deck").Count - (drew ? 1 : 0), Zone(view, "deck").Count);
        // 连续待选沿用同一序号，等对方收到最后一次选择后的快照。
        var other = await blue.View(v => v.Seq == view.Seq && v.Action.Choice is null, token);
        Assert.Equal(drew, other.Log.Any(l => l.Text.Contains("演习甲")));
        Assert.Contains(other.Log, l => l.Text.Contains("洗混指令牌堆"));
        Assert.DoesNotContain(other.Log, l => l.Text.Contains("演习乙") || l.Text.Contains("演习丙"));
        Assert.All(Zone(other, "hand").Cards, c => Assert.Null(c.DefId));
        Assert.Equal(Zone(view, "hand").Cards.Length, Zone(other, "hand").Cards.Length);
        if (drew)
            Assert.Equal("p1-card-02", Zone(view, "hand").Cards.Single().DefId);
        else
            Assert.Empty(Zone(view, "hand").Cards);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(cardId, Zone(undo, "hand").Cards.Single().Id);
        Assert.Equal(Zone(start, "deck").Count, Zone(undo, "deck").Count);
        Assert.Equal(2, undo.Action.ActionsLeft);
        Assert.Equal(0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("single")]
    [InlineData("choose")]
    [InlineData("expired")]
    [InlineData("cancel")]
    [InlineData("removed")]
    public async Task BorrowCommandUsesOnePublicInstanceForOneRound(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string source = "p1-card-01", target = "p2-card-02";
        var room = await Create(http, token, [
            Effect("borrow", "card", source, RuleTiming.CommandCardPlay, """{"type":"borrowCommand"}""") with
                { Cost = new("action", 1) },
            Effect("bonus", "card", target, RuleTiming.CommandCardPlay,
                """{"type":"resource","target":"owner","resourceId":"vp-p1","delta":1}""")
        ], demo => demo with
        {
            Cards = demo.Cards.Select(c => c.Id switch
            {
                source => c with { CommandUser = new(null, null, null) { AnyFigure = true } },
                "p2-card-03" => c with { CommandCancel = new(true, 3, null) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        await Place(blue, "p2", 3, 1, token);
        static ZoneView Zone(TableView v, string id) => v.Zones.Single(z => z.Id == id);
        static object Play(string id) => new { type = "card.playCommands", plays = new[] { new { cardId = id } } };
        var hand = await red.Apply(new { type = "card.add", defId = source, zoneId = "p1-hand" }, token);
        var cardId = Zone(hand, "p1-hand").Cards.Single().Id;
        var borrow = new { type = "card.playCommands", plays = new[] { new { cardId, figureId = actor.FigureIds[0] } } };
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        Assert.Equal("对手弃牌堆没有可借用的指令牌", Assert.Single((await red.Commands(token)).Cards).Reason);
        if (mode == "empty")
        {
            Assert.Equal("对手弃牌堆没有可借用的指令牌", (await red.Do(borrow, token)).Error);
            return;
        }
        const string discard = "p2-discard";
        var add = new { type = "card.add", defId = target, zoneId = discard };
        var first = Zone(await blue.Apply(add, token), discard).Cards.Single().Id;
        var id = mode == "choose" ? Zone(await blue.Apply(add, token), discard).Cards.Last().Id : first;
        Assert.False((await red.Do(Play(id), token)).Ok);
        Assert.Contains(actor.FigureIds[0], Assert.Single((await red.Commands(token)).Cards).FigureIds);
        var view = await red.Apply(borrow, token);
        if (mode == "choose")
        {
            Assert.Equal(2, view.Action.Choice!.Options!.Length);
            view = await red.Apply(Choose(view, id), token);
            Assert.False((await red.Do(Play(first), token)).Ok);
        }
        Assert.Equal(1, view.Action.ActionsLeft);
        Assert.Empty(Zone(view, "p1-hand").Cards);
        Assert.Equal(id, Assert.Single(Zone(view, "p1-hand").BorrowedCommandIds!));
        Assert.Null(Zone(await blue.View(v => v.Seq == view.Seq, token), "p1-hand").BorrowedCommandIds);
        Assert.Contains(Zone(view, discard).Cards, c => c.Id == id);
        var borrowed = Assert.Single((await red.Commands(token)).Cards);
        Assert.Equal(id, borrowed.CardId);
        Assert.True(borrowed.WithoutFigure);
        if (mode is "expired" or "removed")
        {
            if (mode == "expired")
            {
                await red.Apply(new { type = "activation.end" }, token);
                view = await red.Apply(new { type = "round.end" }, token);
            }
            else
            {
                var moved = await blue.Apply(new { type = "card.move", cardId = id, toZoneId = "p2-hand" }, token);
                view = await red.View(v => v.Seq == moved.Seq, token);
            }
            Assert.False((await red.Do(Play(id), token)).Ok);
            Assert.Null(Zone(view, "p1-hand").BorrowedCommandIds);
            return;
        }
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", defId = "p2-card-03", zoneId = "p2-hand" }, token);
        view = await red.Apply(Play(id), token);
        if (mode == "cancel")
        {
            var pending = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Equal("p2", Zone(pending, "p1-play").Cards.Single(c => c.Id == id).CommandReturnSeat);
            view = await blue.Apply(Choose(pending, Zone(pending, "p2-hand").Cards.Single().Id), token);
        }
        Assert.Equal(mode == "cancel" ? 0 : 1, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Null(Zone(view, discard).Cards.Single(c => c.Id == id).CommandReturnSeat);
        Assert.False((await red.Do(Play(id), token)).Ok);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(id, Assert.Single(Zone(undo, "p1-hand").BorrowedCommandIds!));
        Assert.Contains(Zone(undo, discard).Cards, c => c.Id == id);
    }

    [Theory]
    [InlineData("play")]
    [InlineData("skip")]
    [InlineData("decline")]
    [InlineData("over")]
    [InlineData("different")]
    [InlineData("unrestricted")]
    public async Task GroupEndCommandChecksThePairBeforeRevealingTheCard(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var same = mode == "unrestricted" ? "false" : "true";
        var response = Effect("relay", "card", card, RuleTiming.ActivationGroupEnd,
            $$$"""
            {"type":"insertGroupActivation","target":{"kind":"playerChoice","objectKind":"deploymentGroup","relation":"ally"},
             "maxCombinedCost":9,"samePrintedName":{{{same}}},"optional":true}
            """) with { Source = new("card", card) { CommandResponse = "groupEnd" } };
        var room = await Create(http, token, [response], demo =>
        {
            var unit = demo.Units.Single(u => u.Id == Unit) with { Name = "巡逻队", Cost = 4, Figures = 1 };
            return demo with
            {
                Units = [.. demo.Units.Select(u => u.Id == Unit ? unit : u),
                    unit with { Id = "second", Name = "增援队",
                        PrintedName = mode is "different" or "unrestricted" ? null : unit.Name,
                        Cost = mode == "over" ? 6 : 5 },
                    unit with { Id = "costly", Cost = 6 }]
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var first = await Place(red, "p1", 1, 1, token);
        await Place(blue, "p2", 4, 1, token);
        async Task<string> Deploy(string unitDefId, int x)
        {
            var group = (await red.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token)).Groups[^1];
            await red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
            return group.Id;
        }
        var second = await Deploy("second", 2);
        await Deploy("costly", 3);
        await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "activation.start", groupId = first.Id }, token);
        var end = await red.Apply(new { type = "activation.end" }, token);
        if (mode is "over" or "different")
        {
            Assert.Null(end.Action.Choice);
            Assert.Single(end.Zones.Single(z => z.Id == "p1-hand").Cards);
            return;
        }
        Assert.Equal(["play", "@skip"], end.Action.Choice!.Options!.Select(o => o.Id));
        var hidden = await blue.View(v => v.Seq == end.Seq, token);
        Assert.Null(hidden.Action.Choice!.Options);
        var result = await red.Apply(Choose(end, mode == "skip" ? "@skip" : "play"), token);
        if (mode != "skip")
        {
            Assert.Equal([second, "@skip"], result.Action.Choice!.Options!.Select(o => o.Id));
            result = await red.Apply(Choose(result, mode == "decline" ? "@skip" : second), token);
        }
        Assert.Equal(mode is "skip" or "decline" ? null : second, result.Activation?.GroupId);
        Assert.Single(result.Zones.Single(z => z.Id == (mode == "skip" ? "p1-hand" : "p1-discard")).Cards);
        var undone = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(first.Id, undone.Activation?.GroupId);
        Assert.Single(undone.Zones.Single(z => z.Id == "p1-hand").Cards);
    }

    [Theory]
    [InlineData("equal")]
    [InlineData("cheaper")]
    [InlineData("over")]
    [InlineData("unrelated")]
    [InlineData("skip")]
    [InlineData("cancel")]
    public async Task GroupExchangeRequiresAnAffordablePairWithAnAllowedTag(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p1-card-01";
        var effect = Effect("exchange", "card", card, RuleTiming.ActivationGroupEnd,
            """{"type":"exchangeGroupReadiness","sharedTags":["guard","scout"]}""") with
        {
            Source = new("card", card) { CommandResponse = "groupEnd" }
        };
        var room = await Create(http, token, [effect], demo =>
        {
            var source = demo.Units.Single(u => u.Id == Unit) with
            {
                Cost = mode switch { "cheaper" => 3, "over" => 5, _ => 4 },
                Figures = 1, Tags = ["standard", "guard"]
            };
            return demo with
            {
                Cards = demo.Cards.Select(c => c.Id == card ? c with { Cost = 1 }
                    : c.Id == "p2-card-01" ? c with { CommandCancel = new(true, 1, null) } : c).ToArray(),
                Units = [.. demo.Units.Select(u => u.Id == Unit ? source : u),
                    source with { Id = "reserve", Cost = 4, Notes = "guard",
                        Tags = mode == "unrelated" ? ["standard", "scout"] : ["guard", "scout"] },
                    source with { Id = "small", Cost = 2 }]
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var first = await Place(red, "p1", 1, 1, token);
        await Place(blue, "p2", 4, 1, token);
        async Task<string> Deploy(string unitDefId, int x)
        {
            var group = (await red.Apply(new { type = "group.create", unitDefId, owner = "p1" }, token)).Groups[^1];
            await red.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y = 1 }, token);
            return group.Id;
        }
        var reserve = await Deploy("reserve", 2);
        await Deploy("small", 3);
        await red.Apply(new { type = "card.add", defId = card, zoneId = "p1-hand" }, token);
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", defId = "p2-card-01", zoneId = "p2-hand" }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "activation.start", groupId = first.Id }, token);
        var view = await red.Apply(new { type = "activation.end" }, token);
        static bool Spent(TableView table, string id) => table.Groups.Single(g => g.Id == id).Activated;
        if (mode is not ("over" or "unrelated"))
        {
            Assert.Equal(["play", "@skip"], view.Action.Choice!.Options!.Select(o => o.Id));
            var hidden = await blue.View(v => v.Seq == view.Seq, token);
            Assert.Null(hidden.Action.Choice!.Options);
            view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
            if (mode == "cancel")
            {
                var cancel = await blue.View(v => v.Seq == view.Seq, token);
                var id = Assert.Single(cancel.Zones.Single(z => z.Id == "p2-hand").Cards).Id;
                var done = await blue.Apply(Choose(cancel, id), token);
                view = await red.View(v => v.Seq == done.Seq, token);
            }
            else if (mode != "skip")
            {
                Assert.Equal(reserve, Assert.Single(view.Action.Choice!.Options!).Id);
                view = await red.Apply(Choose(view, reserve), token);
                Assert.False(Spent(view, reserve));
                Assert.True(Spent(view, first.Id));
                Assert.Equal(first.Id, Assert.Single(view.Action.Choice!.Options!).Id);
                view = await red.Apply(Choose(view, first.Id), token);
            }
        }
        var swapped = mode is "equal" or "cheaper";
        Assert.Null(view.Action.Choice);
        Assert.Equal(swapped, Spent(view, reserve));
        Assert.Equal(!swapped, Spent(view, first.Id));
        Assert.Single(view.Zones.Single(z => z.Id == (swapped || mode == "cancel" ? "p1-discard" : "p1-hand")).Cards);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(first.Id, undo.Activation?.GroupId);
        Assert.False(Spent(undo, reserve));
        Assert.Single(undo.Zones.Single(z => z.Id == "p1-hand").Cards);
    }

    [Theory]
    [InlineData("own")]
    [InlineData("enemy")]
    [InlineData("both")]
    [InlineData("cancel")]
    [InlineData("wrongTag")]
    [InlineData("wrongUser")]
    [InlineData("empty")]
    [InlineData("spent")]
    [InlineData("start")]
    [InlineData("end")]
    [InlineData("phase")]
    [InlineData("skip")]
    [InlineData("physical")]
    public async Task CommandCopyUsesDiscardTemplateAndDiscardsOnlyPhysicalCard(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string copy = "p1-card-01", template = "p2-card-01";
        var response = mode is "start" or "end" or "skip" or "physical";
        var phase = mode == "phase";
        var timing = response ? mode == "end" ? RuleTiming.ActivationEnd : RuleTiming.ActivationStart
            : RuleTiming.CommandCardPlay;
        var effect = Effect("order", "card", template, timing,
            """{"type":"applyCondition","conditionId":"ready","target":{"kind":"self"}}""") with
        {
            Source = new("card", template) { CommandResponse = response ? mode == "end" ? "ending" : "active" : null },
            Cost = response || phase ? null : new("action", 1)
        };
        var room = await Create(http, token, [effect], demo => demo with
        {
            Conditions = [.. demo.Conditions, new("ready", "准备", "#8866aa")],
            Units = demo.Units.Select(u => u with { Tags = ["scout"] }).ToArray(),
            Cards = demo.Cards.Select(c => c.Id switch
            {
                copy => c with { CommandCopyTag = "scout", Cost = 2,
                    CommandUser = new(null, null, null) { UnitDefIds = [mode == "wrongUser" ? Enemy : Unit] } },
                template => c with { Cost = 0, CommandWindow = phase ? RuleTiming.RoundEnd : null,
                    CommandUser = new(null, mode == "physical" ? null : "other", [mode == "wrongTag" ? "heavy" : "scout"]) },
                "p2-card-02" => c with { Cost = 1, CommandCancel = new(true, 0, null) },
                _ => c
            }).ToArray()
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var figureId = actor.FigureIds[0];
        if (mode is "own" or "both")
            await red.Apply(new { type = "card.add", zoneId = "p1-discard", defId = template }, token);
        if (mode is not ("empty" or "own"))
            await blue.Apply(new { type = "card.add", zoneId = "p2-discard", defId = template }, token);
        if (mode == "cancel")
            await blue.Apply(new { type = "card.add", zoneId = "p2-hand", defId = "p2-card-02" }, token);
        var view = await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = copy }, token);
        static CardView[] Cards(TableView v, string zone) => v.Zones.Single(z => z.Id == zone).Cards;
        static string[] Originals(TableView v) => v.Zones.Where(z => z.Kind == "discard")
            .SelectMany(z => z.Cards.Where(c => c.DefId == template).Select(c => z.Id + c.Id)).ToArray();
        var originals = Originals(view);
        var cardId = Assert.Single(Cards(view, "p1-hand")).Id;
        if (mode == "physical")
            await red.Apply(new { type = "card.add", zoneId = "p1-hand", defId = template }, token);
        var play = new { type = "card.playCommands", plays = new[] { new { cardId, figureId } } };
        if (phase)
        {
            view = await red.Apply(new { type = "round.end" }, token);
            view = await red.Apply(Choose(view, figureId), token);
        }
        else
        {
            view = await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
            if (mode == "end")
            {
                Assert.False((await red.Do(play, token)).Ok);
                view = await red.Apply(new { type = "activation.end" }, token);
            }
            if (response)
            {
                view = await red.Apply(Choose(view, mode == "skip" ? "@skip" : "play"), token);
                if (mode == "physical")
                {
                    Assert.Equal(2, view.Action.Choice!.Options!.Length);
                    view = await red.Apply(Choose(view, cardId), token);
                    Assert.Equal(template, Assert.Single(Cards(view, "p1-hand")).DefId);
                }
            }
            else
            {
                if (mode == "spent")
                    for (var i = 0; i < 2; i++)
                        await red.Apply(new { type = "action.move" }, token);
                var preview = await red.Commands(token, play.plays[0]);
                Assert.Equal(mode is not ("empty" or "spent" or "wrongUser" or "wrongTag"), preview.CanSubmit);
                if (mode is "empty" or "spent" or "wrongUser" or "wrongTag")
                {
                    Assert.False((await red.Do(play, token)).Ok);
                    return;
                }
                view = await red.Apply(play, token);
                Assert.Equal(template, Assert.Single(view.Action.Choice!.Options!).Id);
                Assert.Equal(2, view.Action.ActionsLeft);
                var hidden = await blue.View(v => v.Seq == view.Seq, token);
                Assert.Null(hidden.Action.Choice!.Options);
                view = await red.Apply(Choose(view, template), token);
                if (mode == "cancel")
                {
                    var published = Assert.Single(Cards(view, "p1-play"));
                    Assert.Equal(copy, published.CommandOriginalDefId);
                    Assert.Equal(template, published.DefId);
                    var ask = await blue.View(v => v.Seq == view.Seq, token);
                    var canceled = await blue.Apply(Choose(ask, ask.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
                    view = await red.View(v => v.Seq == canceled.Seq, token);
                }
                Assert.Equal(mode == "cancel" ? 2 : 1, view.Action.ActionsLeft);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(originals, Originals(view));
        Assert.Equal(mode is not ("cancel" or "skip"), view.Figures.Single(f => f.Id == figureId).Conditions.Contains("ready"));
        var actual = Cards(view, mode == "skip" ? "p1-hand" : "p1-discard").Single(c => c.Id == cardId);
        Assert.Equal(copy, actual.DefId);
        Assert.Null(actual.CommandOriginalDefId);
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(originals, Originals(undo));
        Assert.Contains(Cards(undo, "p1-hand"), c => c.Id == cardId);
        Assert.DoesNotContain("ready", undo.Figures.Single(f => f.Id == figureId).Conditions);
    }

    [Theory]
    [InlineData(0, "none", 0)]
    [InlineData(1, "play", 1)]
    [InlineData(3, "play", 1)]
    [InlineData(3, "play", 3)]
    [InlineData(3, "skip", 0)]
    [InlineData(3, "cancel", 0)]
    [InlineData(39, "play", 39)]
    [InlineData(2, "win", 1)]
    public async Task DefenderScorePaymentUsesChosenAmountAndUndoesTogether(int balance, string mode, int paid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        const string card = "p2-card-01";
        var response = Effect("trade", "card", card, RuleTiming.AttackBeforeSurges,
            """{"type":"payOpponentScore","storeAs":"paid"}""",
            """{"type":"modifyRoll","roll":"current","field":"damage","delta":{"ref":"paid","multiplier":-1}}""",
            """{"type":"applyCondition","target":{"kind":"self"},"conditionId":"ready"}""") with
        {
            Source = new("card", card) { CommandResponse = "defender" }
        };
        var room = await Create(http, token, [response], demo =>
        {
            var configured = NestedAttackPackage(demo, blueHealth: 20);
            return configured with
            {
                Conditions = [.. demo.Conditions, new("ready", "准备", "#8866aa")],
                Units = configured.Units.Select(u => u with { Figures = 1, Size = new(1, 1),
                    Attack = u.Attack with { Dice = ["strike"], Rerolls = 0 } }).ToArray(),
                Cards = demo.Cards.Select(c => c.Id == card
                    ? c with { Cost = 0, CommandUser = new(null, null, null) { AnyFigure = true } }
                    : mode == "cancel" && c.Id == "p1-card-02" ? c with { Cost = 1, CommandCancel = new(true, 0, null) }
                    : c).ToArray()
            };
        });
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "甲", "p1", token);
        await blue.Join(room, "乙", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var victim = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        await blue.Apply(new { type = "card.add", defId = card, zoneId = "p2-hand" }, token);
        if (mode == "cancel")
            await red.Apply(new { type = "card.add", defId = "p1-card-02", zoneId = "p1-hand" }, token);
        if (balance > 0)
            await blue.Apply(new { type = "tracker.set", trackerId = "vp-p2", value = balance }, token);
        if (mode == "win")
            await red.Apply(new { type = "tracker.set", trackerId = "vp-p1", value = 39 }, token);
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var view = await red.Apply(new { type = "attack.declare", attackerFigureId = actor.FigureIds[0],
            target = new { kind = "figure", id = victim } }, token);
        if (balance > 0)
        {
            Assert.Null(view.Action.Choice!.Options);
            var prompt = await blue.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
            view = await blue.Apply(Choose(prompt, mode == "skip" ? "@skip" : "play"), token);
            if (mode == "cancel")
            {
                var cancel = await red.View(v => v.Seq == view.Seq && v.Action.Choice?.Options is not null, token);
                view = await red.Apply(Choose(cancel, cancel.Action.Choice!.Options!.Single(o => o.Id != "@skip").Id), token);
            }
            if (paid > 0)
            {
                Assert.Equal(Enumerable.Range(1, balance).Select(n => n.ToString()),
                    view.Action.Choice!.Options!.Select(o => o.Id));
                Assert.Equal(balance, view.Trackers.Single(t => t.Id == "vp-p2").Value);
                Assert.DoesNotContain("ready", view.Figures.Single(f => f.Id == victim).Conditions);
                view = await blue.Apply(Choose(view, paid.ToString()), token);
            }
        }
        Assert.Null(view.Action.Choice);
        Assert.Equal(mode == "win", view.SkirmishResult is not null);
        Assert.Equal((mode == "win" ? 39 : 0) + paid, view.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(balance - paid, view.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.Equal(-paid, Assert.Single(view.Rolls).Modifiers.Damage);
        var target = view.Figures.Single(f => f.Id == victim);
        Assert.Equal(Math.Max(0, 2 - paid), target.Damage);
        Assert.Equal(paid > 0, target.Conditions.Contains("ready"));
        var undo = await red.Apply(new { type = "undo" }, token);
        Assert.Empty(undo.Rolls);
        Assert.Null(undo.SkirmishResult);
        Assert.Equal(mode == "win" ? 39 : 0, undo.Trackers.Single(t => t.Id == "vp-p1").Value);
        Assert.Equal(balance, undo.Trackers.Single(t => t.Id == "vp-p2").Value);
        Assert.DoesNotContain("ready", undo.Figures.Single(f => f.Id == victim).Conditions);
        Assert.Single(undo.Zones.Single(z => z.Id == "p2-hand").Cards);
    }

    private static async Task<string> Create(HttpClient http, CancellationToken token, EffectDef[] effects,
        Func<PackageDef, PackageDef>? configure = null, string mode = "skirmish")
    {
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var package = demo with { Id = "effect-test", Effects = effects };
        using var result = await http.PutAsJsonAsync("/api/packages/effect-test", configure?.Invoke(package) ?? package, token);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync(token));
        return await TableSession.Create(http, token, mode, packageId: "effect-test");
    }

    private static async Task<GroupView> Place(TableSession player, string seat, int x, int y, CancellationToken token)
    {
        var created = await player.Apply(new { type = "group.create", unitDefId = seat + "-unit-1", owner = seat }, token);
        var group = created.Groups[^1];
        await player.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, token);
        return group;
    }
}

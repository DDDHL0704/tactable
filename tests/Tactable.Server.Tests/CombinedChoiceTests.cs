using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed partial class EffectRuntimeTests
{
    private static async Task<RoomState> MovementCardRoom(TactableApp app, EffectDef effect)
    {
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with
        {
            Effects = [effect],
            Units = demo.Units.Select(u => u.Id == Enemy ? u with { Strain = 4 } : u).ToArray()
        };
        PackageValidation.Validate(package);
        var room = TestRoom(package) with { Mode = "campaign" };
        room.Board.Map = new("practice", "演练场", 5, 4, [".....", ".....", ".....", "....."], [], null);
        var actor = NoticeFigure("actor", "squad", "p2", Enemy, 1, 1) with { Label = "教员" };
        room.Board.Figures.Add(actor);
        room.Board.Groups.Add(new("squad", "p2", Enemy, "支援组", false, [actor.Id]) { HeroId = "trainer" });
        room.Board.Zones.Add(new("p2-hero-trainer", "p2", "play", "装备区", "all",
            [new("training-card", "p2-card-01", true, false) { HeroId = "trainer" }]));
        return room;
    }

    private static RuleBatch ReloadChoice(RuleBatch batch) =>
        JsonSerializer.Deserialize<RuleBatch>(JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json), Database.Json)!;

    [Theory]
    [InlineData("self")]
    [InlineData("other")]
    [InlineData("none")]
    [InlineData("skip")]
    [InlineData("old")]
    public async Task CombinedMovementGiftUsesOneExhaustionAndKeepsOutsideMoveSeparate(string mode)
    {
        await using var app = new TactableApp();
        // 两英雄战役，开激活可横置，给自己或三格内友军两点。非当前棋子须立即花。
        var gift = Effect("lend-points", "card", "p2-card-01", RuleTiming.ActivationStart,
            """
            {"type":"choose","choiceId":"recipient","required":true,"prompt":"选支援对象",
             "source":{"kind":"range","relation":"ally","range":3,"includeSelf":true,"objectKind":"figure"}}
            """,
            """
            {"type":"extraMovement","points":2,"target":{"kind":"context","selector":"choice.recipient"},
             "immediateOutsideActivation":true}
            """) with
        {
            Mode = "activated", Cost = new() { Exhaust = true }, Visibility = "owner",
            Conditions = JsonSerializer.Deserialize<ConditionExpr>("""
                {"type":"all","all":[
                  {"type":"compare","ref":"activation.figure","operator":"eq","value":{"ref":"source.figure"}},
                  {"type":"hasTargets","target":{"kind":"range","relation":"ally","range":3,"includeSelf":true,"objectKind":"figure"}}]}
                """, Database.Json)
        };
        var room = await MovementCardRoom(app, gift);
        var board = room.Board;
        board.Activation = new("squad", "p2", "actor", 2, []);
        if (mode == "none")
            board.Effects.ActivationLimits["actor"] = new(MovementPointsOnlyFromMove: true);
        if (mode == "other")
        {
            board.Figures.Add(NoticeFigure("ally", "team", "p2", Enemy, 3, 1) with { Label = "队友" });
            board.Groups.Add(new("team", "p2", Enemy, "二组", false, ["ally"]));
        }
        var batch = new RuleBatch("opening");
        var rules = new RuleBatchContext(room, board, "p2", null, new RuleHooks(), batch);
        EffectRuntime.Enqueue(rules, RuleTiming.ActivationStart, "opening", new("p2", "actor"));
        rules.Drain();
        var cards = board.Zones.Single(z => z.Id == "p2-hero-trainer").Cards;
        Assert.False(cards.Single().Exhausted);
        if (mode == "none")
        {
            Assert.Null(batch.Choice);
            return;
        }

        var ask = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Null(ask.View("p1").Combined);
        Assert.Null(ask.View(null).Options);
        var combined = Assert.IsType<CombinedChoiceView>(ask.View("p2").Combined);
        Assert.Equal("giveMovement", combined.Kind);
        Assert.Contains("横置", combined.Prompt);
        Assert.Equal(mode == "other" ? 3 : 2, combined.Options.Length);
        Assert.Contains(combined.Options, o => o.Target?.Id == "actor");
        Assert.Equal("跳过", combined.Options.Last().Label);
        if (mode == "old")
        {
            rules.Resolve("activate");
            Assert.True(cards.Single().Exhausted);
            batch = ReloadChoice(batch);
            Assert.Null(batch.Choice!.Combined);
            rules = new(room, board, "p2", null, new RuleHooks(), batch);
            rules.Resolve("actor");
        }
        else
            rules.ResolveCombined(mode switch { "skip" => EffectRuntime.Skip, "other" => "ally", _ => "actor" });
        rules.Drain();
        if (mode == "other")
        {
            Assert.Equal("ally", batch.Choice?.FigureId);
            Assert.Null(batch.Choice!.Combined);
            rules.Resolve(batch.Choice.Options.First(o => o.Cell == new Cell(3, 2)).Id);
            rules.Drain();
            Assert.Equal(2, board.Figures.Single(f => f.Id == "ally").Y);
        }
        Assert.Null(batch.Choice);
        Assert.Equal(mode != "skip", cards.Single().Exhausted);
        Assert.Equal(mode is "self" or "old" ? 2 : 0, board.ActionState.MovementPoints);
        Assert.Equal(2, board.Activation.ActionsLeft);
    }

    private static EffectDef ImmediateStepResponse() =>
        Effect("dodge-step", "card", "p2-card-01", RuleTiming.FigureEnterSpace,
            """{"type":"extraMovement","target":{"kind":"self"},"points":3,"immediateOutsideActivation":true}""")
            with { Cost = new() { Strain = 1, Exhaust = true, Optional = true },
                Conditions = new("compare") { Ref = "movement.figure.owner", Operator = "eq",
                    Value = JsonSerializer.SerializeToElement("p1") } };

    [Theory]
    [InlineData("move")]
    [InlineData("resume")]
    [InlineData("stay")]
    [InlineData("skip")]
    [InlineData("old")]
    public async Task CombinedMovementResponsePreservesCostAndNeverMovesTheActiveFigure(string mode)
    {
        await using var app = new TactableApp();
        var room = await MovementCardRoom(app, ImmediateStepResponse());
        var board = room.Board;
        var walker = NoticeFigure("walker", "moving", "p1", Unit, 3, 1);
        board.Groups.Add(new("moving", "p1", Unit, "前哨", false, [walker.Id]));
        board.Figures.Add(walker);
        board.Activation = new("moving", "p1", walker.Id, 1, []);
        var batch = new RuleBatch("response");
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        var resume = mode == "resume";
        board.ActionState = board.ActionState with { MovementPoints = 2 };
        var step = new MovementFootprint(new(2, 1), 1, 1);
        rules.StartMovement(walker, resume ? [step, new(new(2, 2), 1, 1)] : [step], 1, 0);
        rules.Drain();
        var ask = Assert.IsType<PendingChoice>(batch.Choice);
        Assert.Null(ask.View("p1").Combined);
        Assert.Equal(2, ask.View("p1").OptionCount);
        var combined = Assert.IsType<CombinedChoiceView>(ask.View("p2").Combined);
        Assert.Equal("moveNow", combined.Kind);
        Assert.Contains("1 疲劳", combined.Prompt);
        var cell = Assert.Single(combined.Options, o => o.Cell == new Cell(1, 2));
        Assert.Equal(new MovementCost(1, 0, 0), cell.MoveCost);
        Assert.Contains(combined.Options, o => o.Label == "付费不走");
        Assert.Contains(combined.Options, o => o.Label == "跳过");
        Assert.Equal(0, board.Figures[0].Strain);
        batch = ReloadChoice(batch);
        rules = new(room, board, "p2", null, new RuleHooks(), batch);
        if (mode == "old")
        {
            rules.Resolve("pay");
            Assert.Equal(1, board.Figures[0].Strain);
            batch = ReloadChoice(batch);
            Assert.Null(batch.Choice!.Combined);
            rules = new(room, board, "p2", null, new RuleHooks(), batch);
            rules.Resolve(cell.Id);
        }
        else
            rules.ResolveCombined(mode switch { "stay" => "stay", "skip" => EffectRuntime.Skip, _ => cell.Id });
        rules.Drain();
        Assert.Null(batch.Choice);
        Assert.Equal(mode == "skip" ? 0 : 1, board.Figures[0].Strain);
        Assert.Equal(mode != "skip", board.Zones.Single(z => z.Id == "p2-hero-trainer").Cards.Single().Exhausted);
        Assert.Equal(mode is "stay" or "skip" ? 1 : 2, board.Figures[0].Y);
        Assert.Equal(walker with { X = 2, Y = resume ? 2 : 1 }, board.Figures[1]);
        Assert.Equal(resume ? 0 : 1, board.ActionState.MovementPoints);
    }

    private static object CombinedAnswer(TableView view, string optionId) => new
    {
        type = "choice.resolve", choiceId = view.Action.Choice!.Id, optionId, combined = true,
        seq = view.Seq, requestId = Guid.NewGuid().ToString()
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrderedMoveWaitsForImmediateMoveToClearTheLanding(bool combined)
    {
        await using var app = new TactableApp();
        var response = ImmediateStepResponse();
        var room = await MovementCardRoom(app, response);
        var hit = OnArrival("hit", "cell:12:6",
            """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":1}""");
        room = room with
        {
            Board = room.Board with { Story = new("practice", "supplies", 1) },
            Package = room.Package with { Effects = [response, hit] }
        };
        var board = room.Board;
        board.Map = new("practice", "演练场", 16, 9,
            Enumerable.Range(0, 9).Select(y => y == 6 ? "~~~~~~~~~~~~~~~~" : "................").ToArray(), [], null);
        board.Figures[0] = board.Figures[0] with { X = 11, Y = 7 };
        board.Story!.HeroGroups.Add("squad");
        var lead = NoticeFigure("lead", "orders", "p1", Unit, 10, 5);
        var walker = NoticeFigure("walker", "moving", "p1", Unit, 10, 4);
        board.Groups.Add(new("orders", "p1", Unit, "指挥", false, [lead.Id]));
        board.Groups.Add(new("moving", "p1", Unit, "前哨", false, [walker.Id]));
        board.Figures.Add(lead);
        board.Figures.Add(walker);
        board.Activation = new(lead.GroupId, lead.Owner, lead.Id, 1, []);
        var batch = new RuleBatch("order");
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        rules.InsertAction(new(walker.Id, "move", 3, null));
        rules.Drain();
        rules.Resolve("cell:12:6");
        rules.Drain();
        Assert.Equal((11, 5), (board.Figures[^1].X, board.Figures[^1].Y));

        // 即时移动经过外层的终点，双方应先后在该格受伤。
        var dest = Assert.Single(batch.Choice!.View("p2").Combined!.Options, o => o.Cell == new Cell(13, 5));
        rules = new(room, board, "p2", null, new RuleHooks(), batch);
        if (combined)
            rules.ResolveCombined(dest.Id);
        else
        {
            rules.Resolve("pay");
            rules.Resolve(dest.Id);
        }
        rules.Drain();
        Assert.Null(batch.Choice);
        var actor = board.Figures[0];
        Assert.Equal((13, 5, 1, 1), (actor.X, actor.Y, actor.Damage, actor.Strain));
        var moved = board.Figures[^1];
        Assert.Equal((12, 6, 1), (moved.X, moved.Y, moved.Damage));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImmediatePointsPauseForRescueOnTheInjuredStepAndResumeOnce(bool combined)
    {
        await using var app = new TactableApp();
        var response = ImmediateStepResponse();
        var room = await MovementCardRoom(app, response);
        var hit = OnArrival("hit", "cell:13:6",
            """{"type":"damage","target":{"kind":"context","selector":"movement.figure"},"amount":1}""");
        var rescue = new EffectDef("aid", 1, new("card", "kit"), "replacement", [RuleTiming.FigureBeforeWound],
            [JsonSerializer.Deserialize<EffectOp>(
                """{"type":"replaceDefeat","operations":[{"type":"recover","resource":"damage","amount":3}]}""",
                Database.Json)!])
        {
            Visibility = "all", Cost = new() { Optional = true, Exhaust = true },
            Conditions = new("hasTargets") { Target = new("context") { Selector = "defeat.figure",
                ObjectKind = "hero", Range = 4, Relation = "ally", ExcludeRef = "source.figure" } }
        };
        room = room with
        {
            Board = room.Board with { Story = new("practice", "supplies", 1) },
            Package = room.Package with
            {
                Cards = [.. room.Package.Cards, new("kit", "急救", "gear", null, null, null, null)],
                Effects = [response, hit, rescue],
                Units = room.Package.Units.Select(u => u.Id == Enemy ? u with { Health = 1 } : u).ToArray()
            }
        };
        var board = room.Board;
        board.Map = new("practice", "演练场", 16, 9,
            Enumerable.Range(0, 9).Select(y => y == 6 ? "............~~~." : "................").ToArray(), [], null);
        board.Figures[0] = board.Figures[0] with { X = 12, Y = 5 };
        // 经过困难格时距救援者正好四格，到了终点就超出范围。
        board.Figures.Add(NoticeFigure("medic", "aid", "p2", Enemy, 9, 6));
        board.Groups.Add(new("aid", "p2", Enemy, "救护", false, ["medic"]) { HeroId = "medic" });
        board.Story!.HeroGroups.UnionWith(board.Groups.Select(g => g.Id));
        board.Zones.Add(new("p2-hero-medic", "p2", "play", "装备区", "all",
            [new("first-aid", "kit", true, false) { HeroId = "medic" }]));
        var walker = NoticeFigure("walker", "moving", "p1", Unit, 10, 5);
        board.Groups.Add(new("moving", "p1", Unit, "前哨", false, [walker.Id]));
        board.Figures.Add(walker);
        board.Activation = new("moving", "p1", walker.Id, 1, []);
        board.ActionState = board.ActionState with { MovementPoints = 2 };
        var batch = new RuleBatch("response");
        var rules = new RuleBatchContext(room, board, "p1", null, new RuleHooks(), batch);
        rules.StartMovement(walker, [new(new(11, 5), 1, 1), new(new(11, 6), 1, 1)], 1, 0);
        rules.Drain();
        var dest = Assert.Single(batch.Choice!.View("p2").Combined!.Options, o => o.Cell == new Cell(14, 7));
        rules = new(room, board, "p2", null, new RuleHooks(), batch);
        if (combined)
            rules.ResolveCombined(dest.Id);
        else
        {
            rules.Resolve("pay");
            rules.Resolve(dest.Id);
        }
        rules.Drain();
        Assert.NotNull(batch.Choice);
        Assert.Equal((13, 6, 1), (board.Figures[0].X, board.Figures[0].Y, board.Figures[0].Strain));
        Assert.Equal(1, board.ActionState.MovementPoints);
        Assert.Equal(2, FigureConditionHooks.PendingRoute(room, batch, "p2")!.Cost);

        batch = ReloadChoice(batch);
        rules = new(room, board, "p2", null, new RuleHooks(), batch);
        rules.Resolve("pay");
        rules.Drain();
        Assert.Null(batch.Choice);
        var actor = board.Figures[0];
        Assert.Equal((14, 7, 1, 0), (actor.X, actor.Y, actor.Strain, actor.Damage));
        Assert.True(board.Zones[^1].Cards[0].Exhausted);
        Assert.Contains(rules.Logs, e => e.Movement?.FigureId == actor.Id && e.Movement.Cost == 3);
        Assert.Equal((11, 6), (board.Figures[^1].X, board.Figures[^1].Y));
        Assert.Equal(0, board.ActionState.MovementPoints);
    }

    [Theory]
    [InlineData("combined")]
    [InlineData("skip")]
    [InlineData("legacy")]
    public async Task CombinedCounterattackPreviewsOnlyTheDefendersAttackAndReplaysDice(string mode)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var counter = Effect("training-counter", "unit", Unit, RuleTiming.AttackDeclare,
            """
            {"type":"choose","choiceId":"reply","chooseSeat":"attack.target.owner","required":false,
             "prompt":"要反击吗？","source":[{"id":"respond","label":"反击",
              "condition":{"type":"canAttack","ref":"attack.target","targetRef":"source.figure"}}]}
            """,
            """
            {"type":"if","condition":{"type":"compare","ref":"choice.reply","operator":"eq","value":"respond"},
             "then":[{"type":"extraAttack","attacker":{"kind":"context","selector":"attack.target","objectKind":"figure"},
                     "target":{"kind":"context","selector":"source.figure","objectKind":"figure"}}]}
            """) with
        {
            Visibility = "all",
            Conditions = new("compare") { Ref = "attack.attacker", Operator = "eq",
                Value = JsonSerializer.SerializeToElement(new { @ref = "source.figure" }) }
        };
        var room = await Create(http, token, [counter], p => NestedAttackPackage(p, 24, 24));
        await using var red = new TableSession(app) { ConfirmAttacks = false };
        await using var blue = new TableSession(app) { ConfirmAttacks = false };
        await red.Join(room, "红", "p1", token);
        await blue.Join(room, "蓝", "p2", token);
        var actor = await Place(red, "p1", 1, 1, token);
        var from = actor.FigureIds[0];
        var to = (await Place(blue, "p2", 2, 1, token)).FigureIds[0];
        await red.Apply(new { type = "activation.start", groupId = actor.Id }, token);
        var declare = new { type = "attack.declare", attackerFigureId = from, target = new { kind = "figure", id = to } };
        var waiting = await red.Apply(declare, token);
        Assert.Null(waiting.Action.Choice!.Combined);
        var first = await blue.View(v => v.Seq == waiting.Seq, token);
        var combined = Assert.IsType<CombinedChoiceView>(first.Action.Choice!.Combined);
        Assert.Equal("counterattack", combined.Kind);
        Assert.Equal(to, combined.Attack!.AttackerFigureId);
        Assert.Equal(from, combined.Attack.Target!.Id);
        var preview = await blue.Invoke<AttackPreview>("QueryAttackPreview", [combined.Attack], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        Assert.False((await red.Invoke<AttackPreview>("QueryAttackPreview", [combined.Attack], token)).CanSubmit);
        Assert.Empty(Assert.Single(app.Services.GetRequiredService<RoomStore>().LoadActive()).Board.Rolls);
        if (mode == "skip")
        {
            var skipped = await blue.Apply(CombinedAnswer(first, EffectRuntime.Skip), token);
            Assert.Equal(from, Assert.Single(skipped.Rolls).AttackerFigureId);
            return;
        }
        if (mode == "legacy")
        {
            var pending = await blue.Apply(Choose(first, "respond"), token);
            Assert.Equal("attack.confirm", pending.Action.Choice!.Kind);
            Assert.Null(pending.Action.Choice.Combined);
            await using var restarted = new TactableApp(app.DataPath);
            await using var returning = new TableSession(restarted, blue.PlayerId) { ConfirmAttacks = false };
            var loaded = await returning.Connect(room, "蓝", token);
            Assert.Equal(pending.Action.Choice.Id, loaded.Action.Choice!.Id);
            Assert.Equal(2, (await returning.Apply(Choose(loaded, "attack"), token)).Rolls.Count);
            return;
        }
        var played = await blue.Apply(CombinedAnswer(first, "respond"), token);
        Assert.Null(played.Action.Choice);
        Assert.Equal([to, from], played.Rolls.Select(r => r.AttackerFigureId));
        Assert.Equal(1, played.Action.ActionsLeft);
        await red.Apply(new { type = "undo" }, token);
        var again = await red.Apply(declare, token);
        var second = await blue.View(v => v.Seq == again.Seq && v.Action.Choice?.Combined != null, token);
        var replay = await blue.Apply(CombinedAnswer(second, "respond"), token);
        Assert.Equal(played.Rolls.SelectMany(r => r.Dice), replay.Rolls.SelectMany(r => r.Dice));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedAttackTargetCanStillGoBackBeforeConfirming(bool large)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var grant = Effect("quick-shot", "unit", Unit, RuleTiming.EffectActivate,
            """{"type":"extraAttack","attacker":{"kind":"self"}}""") with
            { Mode = "activated", Cost = new("action", 1) };
        var room = await Create(http, token, [grant], p =>
        {
            var configured = NestedAttackPackage(p);
            return configured with
            {
                Units = configured.Units.Select(u => u.Id == Enemy && large ? u with { Size = new(2, 2) }
                    : u.Id == "p2-unit-2" ? u with { Size = new(1, 1) } : u).ToArray()
            };
        });
        await using var player = new TableSession(app) { ConfirmAttacks = false };
        await player.Join(room, "红", "p1", token);
        var attacker = await Place(player, "p1", 1, 1, token);
        var first = (await Place(player, "p2", 2, 1, token)).FigureIds[0];
        var created = await player.Apply(new { type = "group.create", unitDefId = "p2-unit-2", owner = "p2" }, token);
        var second = created.Groups[^1].FigureIds[0];
        await player.Apply(new { type = "figure.move", figureId = second, x = 1, y = 2 }, token);
        var table = await player.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var action = Assert.Single(table.Action.Available, a => a.Type == "effect.activate");
        table = await player.Apply(new { type = "effect.activate", effectId = action.Id }, token);
        var targets = table.Action.Choice!;
        Assert.Equal("attackTarget", targets.Combined?.Kind);
        Assert.Equal(large ? 1 : 2, targets.Combined!.Options.Length);
        var old = await player.Apply(Choose(table, targets.Options!.Single(o => o.Target!.Id == first).Id), token);
        if (large)
        {
            Assert.Equal("attack.cell", old.Action.Choice!.Kind);
            Assert.Null(old.Action.Choice.Combined);
            old = await player.Apply(Choose(old, old.Action.Choice.Options!.First().Id), token);
        }
        Assert.Equal("attack.confirm", old.Action.Choice!.Kind);
        Assert.Contains(old.Action.Choice.Options!, o => o.Id == "back");
        table = await player.Apply(Choose(old, "back"), token);
        Assert.Empty(table.Rolls);
        var other = table.Action.Choice!.Combined!.Options.Single(o => o.Target!.Id == second);
        var plan = table.Action.Choice.Combined.Attack! with { Target = other.Target, Cell = other.Cell };
        var preview = await player.Invoke<AttackPreview>("QueryAttackPreview", [plan], token);
        Assert.True(preview.CanSubmit, preview.Reason);
        // 带余单的非花电答复要在分派前拒绝。原问仍能正常答，整批只推进一次。
        var invalid = await player.Do(new
        {
            type = "choice.resolve", choiceId = table.Action.Choice.Id, optionId = other.Id, combined = true,
            nextSurgeIds = Array.Empty<string>(), table.Seq, requestId = Guid.NewGuid().ToString()
        }, token);
        Assert.False(invalid.Ok);
        Assert.Contains("只有花电", invalid.Error);
        var completed = await player.Apply(CombinedAnswer(table, other.Id), token);
        Assert.Null(completed.Action.Choice);
        Assert.Equal(second, Assert.Single(completed.Rolls).Target!.Id);
        Assert.Equal(1, completed.Action.ActionsLeft);
    }
}

using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Xunit;

namespace Tactable.Server.Tests;

public sealed class ActivationTests
{
    [Fact]
    public async Task TurnsAlternateThenSkipTheExhaustedSeatAndEnterStatus()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var redGroup = await Place(red, "p1", 1, 1, token);
        var redNext = await Place(red, "p1", 1, 2, token);
        var blueGroup = await Place(blue, "p2", 3, 1, token);
        var created = await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token);
        var redLast = created.Groups[^1];
        var before = await red.Apply(new { type = "figure.move", figureId = redLast.FigureIds[0], x = 1, y = 3 }, token);
        var names = Option(before, "activation.start").TargetLabels!;
        Assert.Equal($"{redGroup.Label}（第 1 组）", names[redGroup.Id]);
        Assert.Equal($"{redNext.Label}（第 2 组）", names[redNext.Id]);
        Assert.Equal($"{redLast.Label}（第 3 组）", names[redLast.Id]);
        Assert.DoesNotContain(blueGroup.Id, names.Keys);
        Assert.Equal(0, before.Action.BaseActions);

        Assert.False((await blue.Do(new { type = "activation.start", groupId = blueGroup.Id }, token)).Ok);
        var started = await red.Apply(new { type = "activation.start", groupId = redGroup.Id }, token);
        Assert.Equal("p1", started.Action.ActiveSeat);
        Assert.Equal(names[redGroup.Id], started.Groups.Single(group => group.Id == redGroup.Id).DisplayLabel);
        var active = started.Figures.Single(figure => figure.Id == redGroup.FigureIds[0]);
        Assert.Equal($"{active.Label}（第 1 组）", active.DisplayLabel);
        Assert.Contains(started.Log, entry => entry.Seq == started.Seq &&
            entry.Text.Contains($"{active.DisplayLabel}开始行动"));
        Assert.Equal(2, started.Action.BaseActions);
        Assert.Equal(2, started.Action.ActionsLeft);
        Assert.DoesNotContain(started.Action.Available, option => option.Type == "rest");
        var first = await red.Apply(new { type = "action.move" }, token);
        Assert.Equal(1, first.Action.ActionsLeft);
        Assert.Equal(4, first.Action.MovementPoints);

        var second = await red.Apply(new { type = "action.move" }, token);
        Assert.Equal(0, second.Action.ActionsLeft);
        Assert.Equal(8, second.Action.MovementPoints);
        Assert.Contains(second.Log, row => row.Seq == second.Seq && row.Summary == $"{active.DisplayLabel}移动点4→8");
        Assert.Equal("本次激活的行动已用完", Option(second, "attack").Reason);
        var passed = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p2", passed.Action.ActiveSeat);

        await blue.Apply(new { type = "activation.start", groupId = blueGroup.Id }, token);
        var passedBack = await blue.Apply(new { type = "activation.end" }, token);
        Assert.Equal("p1", passedBack.Action.ActiveSeat);
        Assert.Equal(names[redNext.Id], Option(passedBack, "activation.start").TargetLabels![redNext.Id]);
        await red.Apply(new { type = "activation.start", groupId = redNext.Id }, token);
        Assert.Equal("p1", (await red.Apply(new { type = "activation.end" }, token)).Action.ActiveSeat);
        await red.Apply(new { type = "activation.start", groupId = redLast.Id }, token);

        var status = await red.Apply(new { type = "activation.end" }, token);
        Assert.Equal("status", status.Action.Phase);
        Assert.Equal(1, status.Round);
        Assert.True(Option(status, "statusDone").Enabled);
        Assert.False((await blue.Do(new { type = "round.statusDone" }, token)).Ok);
        var nextRound = await red.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal(2, nextRound.Round);
        Assert.Equal("p2", nextRound.Action.ActiveSeat);
    }

    [Theory]
    [InlineData("p1", "p2")]
    [InlineData("p2", "p1")]
    public async Task SkirmishCardsReadyTogetherOnStatusConfirmationAndUndoRestoresBoth(string firstSeat, string secondSeat)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        await using var first = new TableSession(app);
        await using var second = new TableSession(app);
        await first.Join(roomId, "先手方", firstSeat, token);
        await second.Join(roomId, "后手方", secondSeat, token);
        await first.Apply(new { type = "initiative.set", seat = firstSeat }, token);
        var firstGroup = await Place(first, firstSeat, 1, 1, token);
        var secondGroup = await Place(second, secondSeat, 3, 1, token);

        async Task<TableView> ExhaustCard(TableSession player, string seat)
        {
            var zoneId = $"{seat}-play";
            var view = await player.Apply(new { type = "card.add", defId = $"{seat}-card-01", zoneId }, token);
            var cardId = Assert.Single(view.Zones.Single(zone => zone.Id == zoneId).Cards).Id;
            return await player.Apply(new { type = "card.setExhausted", cardId, exhausted = true }, token);
        }

        static void AssertCards(TableView view, bool exhausted)
        {
            foreach (var zoneId in new[] { "p1-play", "p2-play" })
                Assert.Equal(exhausted, Assert.Single(view.Zones.Single(zone => zone.Id == zoneId).Cards).Exhausted);
        }

        await ExhaustCard(first, firstSeat);
        AssertCards(await ExhaustCard(second, secondSeat), exhausted: true);
        await first.Apply(new { type = "activation.start", groupId = firstGroup.Id }, token);
        await first.Apply(new { type = "activation.end" }, token);
        await second.Apply(new { type = "activation.start", groupId = secondGroup.Id }, token);
        var status = await second.Apply(new { type = "activation.end" }, token);
        Assert.Equal("status", status.Action.Phase);
        Assert.Equal(1, status.Round);
        Assert.Equal(firstSeat, status.Initiative);
        AssertCards(status, exhausted: true);

        Assert.False((await second.Do(new { type = "round.statusDone" }, token)).Ok);
        var nextRound = await first.Apply(new { type = "round.statusDone" }, token);
        Assert.Equal("activation", nextRound.Action.Phase);
        Assert.Equal(2, nextRound.Round);
        Assert.Equal(secondSeat, nextRound.Initiative);
        AssertCards(nextRound, exhausted: false);

        var undone = await first.Apply(new { type = "undo" }, token);
        Assert.Equal("status", undone.Action.Phase);
        Assert.Equal(1, undone.Round);
        Assert.Equal(firstSeat, undone.Initiative);
        AssertCards(undone, exhausted: true);
    }

    [Fact]
    public async Task ManualAttackChargesAndResolvesBleedingOnlyOnTheRollAndUndoesEachOperation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var package = demo with
        {
            Id = "manual-roll", Conditions = [.. demo.Conditions, new("bleed", "流血", "#cc0000")],
            Units = demo.Units.Select(unit => unit.Id == "p2-unit-1" ? unit with { Strain = 4 } : unit).ToArray()
        };
        using var imported = await http.PutAsJsonAsync("/api/packages/manual-roll", package, token);
        imported.EnsureSuccessStatusCode();
        var room = await TableSession.Create(http, token, "campaign", package.Id);
        await using var red = new TableSession(app);
        await using var blue = new TableSession(app);
        await red.Join(room, "红方", "p1", token);
        await blue.Join(room, "蓝方", "p2", token);
        var attacker = await Place(blue, "p2", 1, 1, token);
        var defender = await Place(red, "p1", 2, 1, token);
        var figureId = attacker.FigureIds[0];
        await blue.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "bleed" } }, token);
        await blue.Apply(new { type = "activation.start", groupId = attacker.Id, figureId }, token);
        var rolled = await blue.Apply(new
        {
            type = "attack.roll", attackerFigureId = figureId, targetFigureId = defender.FigureIds[0],
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        }, token);
        var rollId = Assert.Single(rolled.Rolls).Id;
        CheckSpent(rolled);
        await blue.Apply(new { type = "roll.reroll", rollId, dieIndex = 0 }, token);
        var applied = await blue.Apply(new { type = "attack.apply", rollId }, token);
        Assert.True(Assert.Single(applied.Rolls).Applied);
        CheckSpent(applied);

        var beforeApply = await blue.Apply(new { type = "undo" }, token);
        Assert.False(Assert.Single(beforeApply.Rolls).Applied);
        Assert.True(beforeApply.Rolls[0].Dice[0].Rerolled);
        CheckSpent(beforeApply);
        var beforeReroll = await blue.Apply(new { type = "undo" }, token);
        Assert.False(Assert.Single(beforeReroll.Rolls).Dice[0].Rerolled);
        CheckSpent(beforeReroll);
        var original = await blue.Apply(new { type = "undo" }, token);
        Assert.Empty(original.Rolls);
        Assert.Equal(2, original.Action.ActionsLeft);
        Assert.Equal(0, original.Figures.Single(item => item.Id == figureId).Strain);

        void CheckSpent(TableView view)
        {
            Assert.Equal(1, view.Action.ActionsLeft);
            Assert.Equal(1, view.Figures.Single(item => item.Id == figureId).Strain);
        }
    }

    [Fact]
    public async Task NonHeroAttackActionLimitSurvivesReconnectAndResetsForTheNextFigure()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await TableSession.Create(http, token);
        var playerId = Guid.NewGuid().ToString();
        await using var red = new TableSession(app, playerId);
        await using var blue = new TableSession(app);
        await red.Join(roomId, "红方", "p1", token);
        await blue.Join(roomId, "蓝方", "p2", token);
        var attacker = await Place(red, "p1", 1, 1, token);
        var defender = await Place(blue, "p2", 2, 1, token);
        var attackerFigureId = attacker.FigureIds[0];
        var nextFigureId = attacker.FigureIds[1];
        var targetFigureId = defender.FigureIds[0];
        await red.Apply(new { type = "figure.move", figureId = nextFigureId, x = 3, y = 1 }, token);
        await red.Apply(new { type = "activation.start", groupId = attacker.Id }, token);
        var roll = new
        {
            type = "attack.roll", attackerFigureId, targetFigureId,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" }
        };
        var rolled = await red.Apply(roll, token);
        Assert.Equal(1, rolled.Action.ActionsLeft);

        await using var reconnected = new TableSession(app, playerId);
        var resumed = await reconnected.Connect(roomId, "红方", token);
        const string reason = "非英雄每次激活只能花一个行动攻击";
        Assert.Equal(reason, Option(resumed, "attack").Reason);
        Assert.Equal(reason, (await reconnected.Do(roll, token)).Error);
        Assert.Equal(reason, (await reconnected.Do(new
        {
            type = "attack.declare", attackerFigureId, target = new { kind = "figure", id = targetFigureId }
        }, token)).Error);
        var undone = await reconnected.Apply(new { type = "undo" }, token);
        Assert.True(Option(undone, "attack").Enabled);
        Assert.Equal(2, undone.Action.ActionsLeft);
        Assert.Empty(undone.Rolls);

        await reconnected.Apply(roll, token);
        var switched = await reconnected.Apply(new { type = "activation.figure", figureId = nextFigureId }, token);
        Assert.Equal(nextFigureId, switched.Action.FigureId);
        Assert.True(Option(switched, "attack").Enabled);
        var nextRoll = await reconnected.Apply(roll with { attackerFigureId = nextFigureId }, token);
        Assert.Equal(1, nextRoll.Action.ActionsLeft);
        Assert.Equal(reason, Option(nextRoll, "attack").Reason);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    public async Task PayAndMoveUndoTogether(int strain, int x)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await CreateCampaign(http, token, single: true);
        await using var hero = new TableSession(app);
        await hero.Join(roomId, "英雄", "p2", token);
        var group = await Place(hero, "p2", 3, 1, token);
        var figureId = group.FigureIds[0];
        var started = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);

        Assert.Contains(started.Log, l => l.Text.Contains(group.Label + "开始行动")
            && !l.Text.Contains("第 1/1 个"));
        var moved = await hero.Apply(new { type = "figure.move", figureId, x, y = 1, strain }, token);
        var figure = moved.Figures.Single(f => f.Id == figureId);
        Assert.Equal(x, figure.X);
        Assert.Equal(strain, figure.Strain);
        Assert.Equal(strain, moved.Action.StrainMoveUses);
        Assert.Equal(2 - strain, moved.Action.StrainMoveRemaining);
        Assert.Equal(0, moved.Action.MovementPoints);
        var logs = moved.Log.Where(l => l.Seq == moved.Seq).ToArray();
        Assert.Contains(logs, l => l.Text.Contains("支付"));
        var walk = Assert.Single(logs, l => l.Movement?.FigureId == figureId);
        Assert.Contains(logs, row => row.Summary?.EndsWith($"支付{strain}疲劳，移动点0→{strain}") == true);
        Assert.Contains($"花{strain}移动点", walk.Summary);
        Assert.Contains($"从第 2 行第 4 列到第 2 行第 {x + 1} 列，花费 {strain} 点移动", walk.Text);
        Assert.DoesNotContain(logs, l => l.Text.Contains("撤销"));
        Assert.Single(logs.Select(l => l.BatchId).Distinct());

        await using var officer = new TableSession(app);
        await officer.Join(roomId, "指挥", "p1", token);
        Assert.Equal("requested", (await hero.Do(new { type = "undo" }, token)).UndoStatus);
        var request = (await officer.View(v => v.UndoRequest != null, token)).UndoRequest!;
        Assert.Contains(group.Label + "从第", request.Summary);
        Assert.DoesNotContain(figure.Label, request.Summary);
        Assert.Equal($"回到第 {request.Seq} 步之前，{walk.Text}，撤销退回 {strain} 点疲劳", request.Summary);
        var accepted = await officer.Apply(new { type = "undo.answer", undoRequestId = request.RequestId, accept = true }, token);
        var undone = await hero.View(v => v.Seq == accepted.Seq && v.UndoRequest is null, token);
        var before = undone.Figures.Single(f => f.Id == figureId);
        Assert.Equal(group.Label + " 1", before.Label);
        Assert.Equal(figure.DisplayLabel, before.DisplayLabel);
        Assert.Equal(3, before.X);
        Assert.Equal(0, before.Strain);
        Assert.Equal(0, undone.Action.StrainMoveUses);
        Assert.Equal(2, undone.Action.StrainMoveRemaining);
        Assert.Equal(0, undone.Action.MovementPoints);
    }

    [Fact]
    public async Task FailedMoveKeepsStrainAndUses()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await CreateCampaign(http, token);
        await using var hero = new TableSession(app);
        await hero.Join(roomId, "英雄", "p2", token);
        var group = await Place(hero, "p2", 3, 1, token);
        var figureId = group.FigureIds[0];
        await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var move = new { type = "figure.move", figureId, x = 4, y = 1, strain = 2 };
        Assert.False((await hero.Do(move with { strain = 1 }, token)).Ok);
        Assert.False((await hero.Do(move with { strain = 3 }, token)).Ok);
        var tired = await hero.Apply(new { type = "figure.adjust", figureId, strain = 3 }, token);
        Assert.Equal(0, tired.Action.StrainMoveUses);
        Assert.Equal(1, tired.Action.StrainMoveRemaining);
        Assert.Equal("疲劳已满，先恢复疲劳再换移动点", (await hero.Do(move, token)).Error);
        var ready = await hero.Apply(new { type = "action.strainMove" }, token);
        Assert.Equal(4, ready.Figures.Single(f => f.Id == figureId).Strain);
        Assert.Equal(0, ready.Action.StrainMoveRemaining);
        await hero.Apply(new { type = "figure.adjust", figureId, strain = -4 }, token);
        Assert.Equal("本次激活已用过两次疲劳换移动点", (await hero.Do(move, token)).Error);
        var twice = await hero.Apply(new { type = "action.strainMove" }, token);
        Assert.False((await hero.Do(move with { strain = 1 }, token)).Ok);
        Assert.Equal(2, twice.Action.MovementPoints);
        Assert.Equal(0, twice.Action.StrainMoveRemaining);
        var moved = await hero.Apply(new { type = "figure.move", figureId, x = 4, y = 1 }, token);
        Assert.Equal(1, moved.Figures.Single(f => f.Id == figureId).Strain);
        Assert.Equal(0, moved.Action.MovementPoints);
        var route = Assert.Single(moved.Log, row => row.Seq == moved.Seq);
        Assert.EndsWith("花2移动点（困难地形 +1）", route.Summary);
    }

    [Fact]
    public async Task StrainResponsePrecedesFirstStep()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.FigureStrainSuffered, RuleHookScope.Mission, 0, "pause-strain", (rules, _) =>
            rules.Ask("p2", "strain", "继续移动？", [new("yes", "继续")], "resume-strain"));
        hooks.RegisterChoice("resume-strain", (_, _, _) => { });
        using var http = app.CreateClient();
        var roomId = await CreateCampaign(http, token);
        await using var hero = new TableSession(app);
        await hero.Join(roomId, "英雄", "p2", token);
        var group = await Place(hero, "p2", 3, 1, token);
        var figureId = group.FigureIds[0];
        await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        var paused = await hero.Apply(new { type = "figure.move", figureId, x = 2, y = 1, strain = 1 }, token);
        Assert.Equal(3, paused.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(1, paused.Action.MovementPoints);
        var payment = Assert.Single(paused.Log.Where(l => l.Seq == paused.Seq)
            .SelectMany(l => l.Changes ?? []), c => c.Kind == "strain");
        Assert.Equal(1, payment.Order);
        var moved = await hero.Apply(new
        {
            type = "choice.resolve", choiceId = paused.Action.Choice!.Id, optionId = "yes", requestId = "walk", seq = paused.Seq
        }, token);
        Assert.Equal(2, moved.Figures.Single(f => f.Id == figureId).X);
        Assert.Equal(0, moved.Action.MovementPoints);
        Assert.Equal(2, Assert.Single(moved.Log, l => l.Seq == moved.Seq && l.Movement is not null).Order);
        var undone = await hero.Apply(new { type = "undo" }, token);
        Assert.Equal(0, undone.Figures.Single(f => f.Id == figureId).Strain);
    }

    [Fact]
    public async Task MovementUsesActualRouteFatigueAndStun()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var roomId = await CreateCampaign(http, token);
        await using var hero = new TableSession(app);
        await hero.Join(roomId, "英雄", "p2", token);
        var group = await Place(hero, "p2", 3, 1, token);
        var figureId = group.FigureIds[0];
        var started = await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
        Assert.Equal("没有可攻击的敌人", Option(started, "attack").Reason);
        Assert.False((await hero.Do(new { type = "figure.move", figureId, x = 4, y = 1 }, token)).Ok);
        await hero.Apply(new { type = "action.strainMove" }, token);
        var bought = await hero.Apply(new { type = "action.strainMove" }, token);
        Assert.Equal(2, bought.Action.MovementPoints);
        Assert.Equal(2, bought.Action.StrainMoveUses);
        Assert.Equal(2, bought.Action.ActionsLeft);
        Assert.Equal(2, bought.Figures.Single(f => f.Id == figureId).Strain);
        Assert.Contains(Option(bought, "figure.move").CellOptions!, cell => cell is [4, 1]);
        var failed = await hero.Do(new { type = "action.strainMove" }, token);
        Assert.Equal("本次激活已用过两次疲劳换移动点", failed.Error);

        var jumped = await hero.Do(new { type = "figure.move", figureId, x = 5, y = 1, path = new[] { new { x = 5, y = 1 } } }, token);
        Assert.False(jumped.Ok);
        var moved = await hero.Apply(new { type = "figure.move", figureId, x = 4, y = 1, path = new[] { new { x = 4, y = 1 } } }, token);
        Assert.Equal(0, moved.Action.MovementPoints);
        var stunned = await hero.Apply(new { type = "figure.adjust", figureId, conditionsAdd = new[] { "stun" } }, token);
        Assert.Equal("眩晕不能主动离格", Option(stunned, "move").Reason);
        Assert.Equal("眩晕不能主动离格", Option(stunned, "figure.move").Reason);
        Assert.Equal("眩晕不能主动离格", Option(stunned, "action.strainMove").Reason);
        Assert.Equal("眩晕时不能攻击，先解除眩晕", Option(stunned, "attack").Reason);
        Assert.Null(Option(stunned, "rest").Reason);
        Assert.Null(Option(stunned, "endActivation").Reason);
        Assert.Equal("眩晕不能主动离格", (await hero.Do(new { type = "action.move" }, token)).Error);
        Assert.Equal("眩晕不能主动离格", (await hero.Do(new { type = "figure.move", figureId, x = 5, y = 1 }, token)).Error);
        Assert.Equal("眩晕时不能攻击，先解除眩晕", (await hero.Do(new { type = "attack.roll", attackerFigureId = figureId }, token)).Error);
        var manual = await hero.Apply(new { type = "figure.move", figureId, x = 5, y = 1, reason = "修正站位" }, token);
        Assert.Contains(manual.Log, entry => entry.Seq == manual.Seq && entry.Text.Contains("修正站位"));
    }

    [Fact]
    public async Task SecondRestPausesEndHookThenResumesIntoCampaignStatusInTheSameBatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        GroupView group;
        TableView paused;
        await using (var app = new TactableApp(storage.DataPath))
        {
            RegisterHooks(app);
            using var http = app.CreateClient();
            roomId = await CreateCampaign(http, token);
            await using var hero = new TableSession(app, playerId);
            await hero.Join(roomId, "英雄", "p2", token);
            group = await Place(hero, "p2", 1, 1, token);
            await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
            var rest = new { type = "figure.rest", figureId = group.FigureIds[0] };
            var first = await hero.Apply(rest, token);
            Assert.Equal(1, first.Action.ActionsLeft);
            // 英雄还能付疲劳换移动点，要自己结束激活。
            var spent = await hero.Apply(rest, token);
            Assert.Equal(0, spent.Action.ActionsLeft);
            Assert.NotNull(spent.Activation);
            paused = await hero.Apply(new { type = "activation.end" }, token);
            Assert.Null(paused.Activation);
            Assert.Equal("activation", paused.Action.Phase);
            Assert.Equal("结束激活？", paused.Action.Choice!.Prompt);
            Assert.DoesNotContain(paused.Log, entry => entry.Text == "进入状态钩子");
            await using var reconnected = new TableSession(app, playerId);
            Assert.Equal(paused.Action.Choice.Id,
                (await reconnected.Connect(roomId, "英雄", token)).Action.Choice!.Id);
        }

        await using var restarted = new TactableApp(storage.DataPath);
        RegisterHooks(restarted);
        await using var restored = new TableSession(restarted, playerId);
        var restoredView = await restored.Connect(roomId, "英雄", token);
        Assert.Equal(paused.Action.Choice!.Id, restoredView.Action.Choice!.Id);
        var status = await restored.Apply(new
        {
            type = "choice.resolve", choiceId = restoredView.Action.Choice.Id, optionId = "yes",
            requestId = "resume", seq = paused.Seq
        }, token);
        Assert.Equal(paused.Seq, status.Seq);
        Assert.Equal("status", status.Action.Phase);
        Assert.Equal("p1", status.Action.ActiveSeat);
        Assert.Equal(1, status.Round);
        Assert.Contains(status.Log, entry => entry.Text == "进入状态钩子");
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(group.Id, undone.Activation?.GroupId);
        Assert.Equal(0, undone.Action.ActionsLeft);
        var undoneBatch = undone.Log.Where(entry => entry.Seq == paused.Seq).ToArray();
        Assert.Single(undoneBatch.Select(entry => entry.BatchId).Distinct());
        Assert.All(undoneBatch, entry => Assert.True(entry.Undone));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemainingMovementAndStrainChoiceSurviveRestart(bool moveFirst)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        await using var storage = new TactableApp();
        var playerId = Guid.NewGuid().ToString();
        string roomId;
        string figureId;
        string? activationId;
        await using (var app = new TactableApp(storage.DataPath))
        {
            using var http = app.CreateClient();
            roomId = await CreateCampaign(http, token);
            await using var hero = new TableSession(app, playerId);
            await hero.Join(roomId, "英雄", "p2", token);
            var group = await Place(hero, "p2", 3, 1, token);
            figureId = group.FigureIds[0];
            await hero.Apply(new { type = "activation.start", groupId = group.Id }, token);
            var move = new { type = "action.move", figureId };
            var rest = new { type = "figure.rest", figureId };
            await hero.Apply(moveFirst ? move : rest, token);
            await hero.Apply(moveFirst ? rest : move, token);
            await hero.Apply(new { type = "action.strainMove" }, token);
            var moved = await hero.Apply(new { type = "figure.move", figureId, x = 4, y = 1 }, token);
            Assert.Equal(3, moved.Action.MovementPoints);
            activationId = moved.Action.ActivationId;
        }

        await using var restarted = new TactableApp(storage.DataPath);
        await using var restored = new TableSession(restarted, playerId);
        var view = await restored.Connect(roomId, "英雄", token);
        Assert.Equal(activationId, view.Action.ActivationId);
        Assert.Equal(0, view.Action.ActionsLeft);
        Assert.Equal(3, view.Action.MovementPoints);
        Assert.Equal(1, view.Action.StrainMoveUses);
        // 移动点用完后还能再付一次疲劳。换满两次、走完最后一步才自动结束。
        var stopped = await restored.Apply(new
        {
            type = "figure.move", figureId, x = 7, y = 1,
            path = new[] { new { x = 5, y = 1 }, new { x = 6, y = 1 }, new { x = 7, y = 1 } }
        }, token);
        Assert.Equal(activationId, stopped.Action.ActivationId);
        Assert.Equal(0, stopped.Action.MovementPoints);
        Assert.True(stopped.Action.Available.Single(option => option.Type == "action.strainMove").Enabled);
        await restored.Apply(new { type = "action.strainMove" }, token);
        var status = await restored.Apply(new { type = "figure.move", figureId, x = 8, y = 1 }, token);
        Assert.Equal("status", status.Action.Phase);
        Assert.Null(status.Action.ActivationId);
        await restored.Apply(new { type = "undo" }, token);
        await restored.Apply(new { type = "undo" }, token);
        var undone = await restored.Apply(new { type = "undo" }, token);
        Assert.Equal(activationId, undone.Action.ActivationId);
        Assert.Equal(3, undone.Action.MovementPoints);

        var defeated = await restored.Apply(new { type = "figure.defeat", figureId }, token);
        Assert.Null(defeated.Action.ActivationId);
        Assert.Equal("status", defeated.Action.Phase);
    }

    private static void RegisterHooks(TactableApp app)
    {
        var hooks = app.Services.GetRequiredService<RuleHooks>();
        hooks.Register(RuleTiming.ActivationEnd, RuleHookScope.Mission, 0, "ask-end", (rules, _) =>
            rules.Ask("p2", "end", "结束激活？", [new("yes", "确定")], "end"));
        hooks.RegisterChoice("end", (_, _, _) => { });
        hooks.Register(RuleTiming.RoundStatus, RuleHookScope.Mission, 0, "log-status",
            (rules, _) => rules.Log("test.status", "进入状态钩子"));
    }

    private static async Task<string> CreateCampaign(HttpClient http, CancellationToken token, bool single = false)
    {
        var package = await StoryDataTests.StoryPackage(http);
        var hero = package["units"]!.AsArray().Single(unit => (string?)unit!["id"] == "p2-unit-1")!;
        hero["strain"] = 4;
        if (single) hero["figures"] = 1;
        using var imported = await StoryDataTests.Import(http, package);
        imported.EnsureSuccessStatusCode();
        return await TableSession.Create(http, token, "campaign", "story-test");
    }

    private static async Task<GroupView> Place(TableSession player, string seat, int x, int y, CancellationToken token)
    {
        var created = await player.Apply(new { type = "group.create", unitDefId = $"{seat}-unit-1", owner = seat }, token);
        var group = created.Groups[^1];
        await player.Apply(new { type = "figure.move", figureId = group.FigureIds[0], x, y }, token);
        return group;
    }

    private static ActionOptionView Option(TableView view, string type) =>
        Assert.Single(view.Action.Available, option => option.Type == type);
}

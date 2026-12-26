using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules.Effects;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class ActivationPeriodTests
{
    [Fact]
    public void NextActivationStartsANewPeriod()
    {
        var board = new BoardState(new("board", "棋盘", 2, 2, ["..", ".."], [], null), 1, "p1");
        var figure = new FigureView("actor", "group", "p1", "p1-unit-1", "步兵", 0, 0, 1, 1, 0, 0, [], [], false);
        var before = EffectRuntime.Period(board, "activation");
        Assert.NotNull(before);
        var activation = ActionEngine.StartFigure(board, new("group", "p1", null, 2, []), figure);
        Assert.Equal(activation.Id, EffectRuntime.Period(board, "activation"));
        Assert.False(EffectRuntime.IsCurrentPeriod(board, "activation", before));
        board.Activation = null;
        Assert.NotEqual(before, EffectRuntime.Period(board, "activation"));
    }

    [Fact]
    public async Task RoundEndAttacksShareOneBonusBetweenActivations()
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var attack = JsonSerializer.Deserialize<EffectOp>(
            """{"type":"extraAttack","attacker":{"kind":"self"},"requireCandidate":true}""", Database.Json)!;
        var bonus = JsonSerializer.Deserialize<EffectOp>("""
            {"type":"markOnce","key":"bonus","scope":"activation","targetRef":"attack.attacker","limit":1,
             "onSuccess":[{"type":"addDie","pool":"attack","die":"strike","count":1}]}
            """, Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u with
            {
                Size = new(1, 1), Figures = 1, Health = 30, Attack = new("melee", ["strike"]), Surges = []
            }).ToArray(),
            Effects = [
                new("bonus", 1, new("scenario", "supplies"), "triggered", [RuleTiming.AttackDeclare], [bonus]),
                new("attack-twice", 1, new("unit", "p1-unit-3"), "triggered", [RuleTiming.RoundEnd], [attack, attack])
            ]
        });
        var a = await game.Group("p1", 3);
        var b = await game.Group("p2", 3);
        var red = game.Red;
        var token = game.Token;
        await red.Apply(new { type = "figure.move", figureId = a.FigureIds[0], x = 1, y = 2 }, token);
        await game.Blue.Apply(new { type = "figure.move", figureId = b.FigureIds[0], x = 2, y = 2 }, token);
        await red.Apply(new { type = "skirmish.setupComplete" }, token);
        await red.Apply(new { type = "activation.start", groupId = a.Id }, token);
        await red.Apply(new { type = "activation.end" }, token);
        await game.Blue.Apply(new { type = "activation.start", groupId = b.Id }, token);
        await game.Blue.Apply(new { type = "activation.end" }, token);
        var view = await red.Apply(new { type = "round.end" }, token);
        while (view.Action.Choice is { } choice)
            view = await game.Choose(red, view, choice.Options!.First().Id);
        var attacks = view.Rolls.Where(r => r.AttackerFigureId == a.FigureIds[0]).ToArray();
        Assert.Equal(new[] { 1, 2 }, attacks.Select(r => r.Dice.Count(d => d.Pool == "attack")).Order());
    }
}

using System.Net.Http.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class DiceTests(TactableApp app) : IClassFixture<TactableApp>
{
    [Fact]
    public async Task RollsCanBeEditedAppliedOnceAndUndone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo", token))!;
        var attackFace = new DieFace(4, 2, 3, 0, 0, 0, null);
        var defenseFace = new DieFace(0, 0, 0, 3, 1, 0, null);
        var package = demo with { Id = "fixed-dice", Dice = demo.Dice.Select(die => die with
        {
            Faces = Enumerable.Repeat(die.Pool == "attack" ? attackFace : defenseFace, 6).ToArray()
        }).ToArray() };
        using var saved = await http.PutAsJsonAsync("/api/packages/fixed-dice", package, token);
        saved.EnsureSuccessStatusCode();

        var room = await TableSession.Create(http, token, packageId: package.Id);
        await using var red = new TableSession(app);
        await red.Join(room, "小红", "p1", token);
        var attacker = (await red.Apply(new { type = "group.create", unitDefId = "p1-unit-1", owner = "p1" }, token))
            .Figures.First().Id;
        var target = (await red.Apply(new { type = "group.create", unitDefId = "p2-unit-1", owner = "p2" }, token))
            .Figures.First(figure => figure.Owner == "p2").Id;
        var view = await red.Apply(new { type = "attack.roll", attackerFigureId = attacker, targetFigureId = target,
            attackDice = new[] { "strike" }, defenseDice = new[] { "guard" } }, token);
        var roll = Assert.Single(view.Rolls);
        var rollId = roll.Id;
        Assert.Null(roll.Tally!.Hit);
        Assert.Equal(1, roll.Tally.NetDamage);
        Assert.All(roll.Dice, die => Assert.InRange(die.Face, 0, 5));

        view = await red.Apply(new { type = "roll.reroll", rollId, dieIndex = 0 }, token);
        Assert.True(view.Rolls[0].Dice[0].Rerolled);
        Assert.Contains("重掷", view.Log[^1].Text);
        view = await red.Apply(new { type = "roll.addDice", rollId, dice = new[] { "aim" }, pool = "attack" }, token);
        Assert.Equal(5, view.Rolls[0].Tally!.NetDamage);
        view = await red.Apply(new { type = "roll.removeDie", rollId, dieIndex = 2 }, token);
        Assert.Equal(1, view.Rolls[0].Tally!.NetDamage);
        view = await red.Apply(new { type = "roll.modify", rollId, pierce = 2, surgeSpent = 1, note = "测试修正" }, token);
        Assert.Equal(3, view.Rolls[0].Tally!.NetDamage);
        Assert.Equal(0, view.Rolls[0].Tally!.NetSurge);
        view = await red.Apply(new { type = "attack.apply", rollId }, token);
        Assert.Equal(3, view.Figures.Single(figure => figure.Id == target).Damage);
        Assert.True(view.Rolls[0].Applied);
        Assert.False((await red.Do(new { type = "attack.apply", rollId }, token)).Ok);
        view = await red.Apply(new { type = "undo" }, token);
        Assert.Equal(0, view.Figures.Single(figure => figure.Id == target).Damage);
        Assert.False(view.Rolls[0].Applied);
        view = await red.Apply(new { type = "dice.roll", dice = new[] { "guard" }, label = "自由骰" }, token);
        Assert.Null(view.Rolls[^1].Tally);
    }
}

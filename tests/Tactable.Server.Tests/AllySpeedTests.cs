using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Game = Tactable.Server.Tests.SkirmishOpeningTests.Game;

namespace Tactable.Server.Tests;

public sealed class AllySpeedTests
{
    [Theory]
    [InlineData(true, "p1", true, 4)]
    [InlineData(false, "p1", true, 4)]
    [InlineData(true, "p2", true, 3)]
    [InlineData(false, "p1", false, 3)]
    public async Task AllySpeedAppliesToInsertedAndNormalMovement(bool inserted, string owner, bool inPlay, int speed)
    {
        await using var game = new Game();
        var demo = await game.Demo();
        var source = demo.Units.Single(u => u.Id == $"{owner}-unit-4") with { Size = new(1, 1) };
        var json = JsonSerializer.SerializeToNode(source, Database.Json)!;
        json["allySpeedBonus"] = JsonSerializer.SerializeToNode(new { tag = "scout", amount = 1 });
        var leader = json.Deserialize<UnitDef>(Database.Json)!;
        var order = JsonSerializer.Deserialize<EffectDef>("""
            {"id":"advance","schemaVersion":1,"source":{"kind":"unit","ref":"p1-unit-1"},
             "mode":"triggered","timing":["activation.start"],
             "operations":[{"type":"insertAction","actionKind":"move","target":{"kind":"ally","tags":["scout"]}}]}
            """, Database.Json)!;
        await game.Join(demo with
        {
            Units = demo.Units.Select(u => u.Id == leader.Id ? leader : u.Id switch
            {
                "p1-unit-1" => u with { Figures = 1 },
                "p1-unit-3" => u with { Tags = ["scout"], Speed = 3, Size = new(1, 1) },
                _ => u
            }).ToArray(),
            Effects = inserted ? [order] : []
        });
        var mover = await game.Group("p1", 3);
        await game.Red.Apply(new { type = "figure.move", figureId = mover.FigureIds.Single(), x = 0, y = 0 }, game.Token);
        var support = await game.Group(owner, 4);
        if (inPlay)
            await (owner == "p1" ? game.Red : game.Blue).Apply(new { type = "figure.move",
                figureId = support.FigureIds.Single(), x = 0, y = 1 }, game.Token);
        if (inserted)
        {
            var commander = await game.Group("p1", 1);
            await game.Red.Apply(new { type = "figure.move", figureId = commander.FigureIds.Single(), x = 1, y = 1 }, game.Token);
            var view = await game.Red.Apply(new { type = "activation.start", groupId = commander.Id }, game.Token);
            var moves = view.Action.Choice!.Options!;
            Assert.Contains(moves, o => o.Id == $"cell:{speed}:0");
            Assert.DoesNotContain(moves, o => o.Id == $"cell:{speed + 1}:0");
        }
        else
        {
            await game.Red.Apply(new { type = "activation.start", groupId = mover.Id }, game.Token);
            var view = await game.Red.Apply(new { type = "action.move" }, game.Token);
            Assert.Equal(speed, view.Action.MovementPoints);
        }
    }
}

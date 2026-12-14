using System.Net.Http.Json;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Tests;

public sealed class SharedDamageEffectTests
{
    [Theory]
    [InlineData("distributeDamage", 3, 0)]
    [InlineData("distributeDamage", 7, 1)]
    [InlineData("distributeStrain", 3, 0)]
    [InlineData("distributeStrain", 7, 1)]
    public async Task RoundEndDistributesDamageOrStrainUpToEachHerosActivationTokens(string operationType, int amount, int thirdHeroPoints)
    {
        await using var app = new TactableApp();
        using var http = app.CreateClient();
        var demo = (await http.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        const string officerUnit = "p1-unit-1";
        const string heroUnit = "p2-unit-1";
        var operation = JsonSerializer.Deserialize<EffectOp>($$$"""
            {"type":"{{{operationType}}}","amount":{{{amount}}},"target":{"kind":"playerChoice","seat":"p2"}}
            """, Database.Json)!;
        var effect = new EffectDef("share-points", 1, new("unit", officerUnit), "triggered",
            [RuleTiming.RoundEnd], [operation]);
        var package = demo with
        {
            Effects = [effect],
            Units = demo.Units.Select(unit => unit.Id == heroUnit ? unit with { Strain = 4 } : unit).ToArray()
        };
        PackageValidation.Validate(package);
        var room = new RoomState("room", "code", "演习", "campaign",
            package, "supplies", DateTimeOffset.UtcNow, [], new(package.Maps[0], 1, "p1"));
        var officer = new FigureView("officer", "officer-group", "p1", officerUnit, "守卫", 1, 1,
            1, 1, 0, 0, [], [], false);
        room.Board.Figures.Add(officer);
        var strain = operationType == "distributeStrain";
        AddFigure("first", heroUnit, 1, 1, 2, strain ? 3 : 0);
        AddFigure("second", heroUnit, 2, 2, 3, strain ? 3 : 0);
        AddFigure("third", heroUnit, 1, 0, 4);
        AddFigure("no-token", heroUnit, 0, 0, 5);
        AddFigure("helper", "p1-unit-2", 2, 0, 6);

        var batch = new RuleBatch("round-end");
        var hooks = new RuleHooks();
        var rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        EffectRuntime.Enqueue(rules, RuleTiming.RoundEnd, batch.Id, new(Seat: "p1", FigureId: officer.Id));
        rules.Drain();

        Assert.Equal(new[] { "first", "second", "third" }, Options());
        rules.Resolve("first");
        rules.Drain();
        Assert.Equal(new[] { "second", "third" }, Options());
        rules.Resolve("second");
        rules.Drain();
        Assert.Equal(new[] { "second", "third" }, Options());
        Assert.All(room.Board.Figures, figure => Assert.Equal(0, figure.Damage));
        Assert.Equal(strain ? 3 : 0, FigureDamage.RequireFigure(room.Board, "first").Strain);

        batch = JsonSerializer.Deserialize<RuleBatch>(JsonSerializer.SerializeToUtf8Bytes(batch, Database.Json), Database.Json)!;
        rules = new RuleBatchContext(room, room.Board, "p1", null, hooks, batch);
        rules.Resolve("second");
        rules.Drain();

        Assert.Null(batch.Choice);
        var first = FigureDamage.RequireFigure(room.Board, "first");
        var second = FigureDamage.RequireFigure(room.Board, "second");
        var third = FigureDamage.RequireFigure(room.Board, "third");
        Assert.Equal((strain ? 0 : 1, strain ? 4 : 0), (first.Damage, first.Strain));
        Assert.Equal((strain ? 1 : 2, strain ? 4 : 0), (second.Damage, second.Strain));
        Assert.Equal((strain ? 0 : thirdHeroPoints, strain ? thirdHeroPoints : 0), (third.Damage, third.Strain));
        Assert.Equal(0, FigureDamage.RequireFigure(room.Board, "helper").Damage);
        Assert.Equal(0, FigureDamage.RequireFigure(room.Board, "no-token").Damage);
        Assert.Equal(2 + thirdHeroPoints, rules.Logs.Count(log => log.Type == "effect.result"));

        void AddFigure(string id, string unit, int tokens, int used, int x, int initialStrain = 0)
        {
            var group = new GroupView(id + "-group", "p2", unit, id, false, [id]).WithActivations(tokens, used);
            room.Board.Groups.Add(group);
            room.Board.Figures.Add(new FigureView(id, group.Id, group.Owner, unit, id, x, 1,
                1, 1, 0, 0, [], [], false) { Strain = initialStrain });
        }

        IEnumerable<string> Options() => Assert.IsType<PendingChoice>(batch.Choice).Options.Select(option => option.Id);
    }
}

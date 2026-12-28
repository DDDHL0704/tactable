using Tactable.Server.Content;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Tests;

public sealed class AttackForecastTests
{
    [Theory]
    [InlineData(false, 0, 0, false)]
    [InlineData(true, 3, 0, false)]
    [InlineData(true, 5, 0, false)]
    [InlineData(true, 2, 4, false)]
    [InlineData(false, 0, 2, false)]
    [InlineData(true, 2, 0, true)]
    [InlineData(false, 0, 0, true)]
    public void EveryFaceCombinationMatchesResolver(bool ranged, int distance, int minimum, bool forced)
    {
        DieFace[] red = [new(1, 0, 1, 0, 0, 0, null), new(0, 2, 2, 0, 0, 0, null), new(1, 0, 1, 0, 0, 0, null)];
        DieFace[] gold = [new(3, 0, 0, 0, 0, 0, null), new(1, 2, 3, 0, 0, 0, null)];
        DieFace[] gray = [new(0, 0, 0, 3, 0, 0, null), new(0, 0, 0, 1, 1, 0, null), new(0, 0, 0, 0, 0, 1, null)];
        var modifiers = new AttackModifiers(Surge: 1, Block: 1, Pierce: 1);
        SurgeAbility[] abilities = [new("a", 1, new(Damage: 1), 2), new("b", 1, new(Accuracy: 2)), new("c", 2, new(Pierce: 3))];
        var forecast = new AttackForecast(modifiers, ranged || minimum > 0 ? Math.Max(distance, minimum) : null, forced, abilities);
        var values = new List<int>();
        var hits = 0;
        foreach (var a in red)
        foreach (var b in gold)
        foreach (var d in gray)
        {
            var outcomes = from n in Enumerable.Range(0, 3)
                           from m in Enumerable.Range(0, 2)
                           from k in Enumerable.Range(0, 2)
                           let ids = Enumerable.Repeat("a", n).Concat(Enumerable.Repeat("b", m)).Concat(Enumerable.Repeat("c", k))
                           let outcome = AttackResolver.Resolve([a, b], [d], modifiers, abilities, ids.ToArray(),
                               distance, ranged, forcedMiss: forced, minimumAccuracy: minimum).Outcome
                           where outcome is not null
                           orderby outcome.Damage descending, outcome.Hit descending
                           select outcome;
            var expected = outcomes.First();
            var actual = forecast.Best(new(a.Damage + b.Damage, a.Surge + b.Surge, a.Accuracy + b.Accuracy,
                d.Block, d.Evade, d.Dodge, null));
            Assert.Equal((expected.Hit, expected.Damage), actual);
            if (expected.Hit) hits++;
            values.Add(expected.Damage);
        }
        var odds = forecast.Evaluate([red, gold], [gray], 3);
        Assert.Equal((double)hits / values.Count, odds.Hit, 10);
        Assert.Equal(values.Average(), odds.DamageMean, 10);
        Assert.Equal((double)values.Count(v => v >= 3) / values.Count, odds.Defeat!.Value, 10);
        Assert.Equal(1d / 3, odds.FullDodge, 10);
        foreach (var part in odds.Damage)
            Assert.Equal((double)values.Count(v => v == part.Value) / values.Count, part.P, 10);
    }
}

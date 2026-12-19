using Microsoft.Data.Sqlite;

namespace Tactable.Server.Tests;

public sealed class ReplayRandomTests
{
    [Fact]
    public void PreviewAgendaShufflePreservesRecordedPositionsAndPicksDeterministicPositionForOldSaves()
    {
        var shuffle = new Table.AgendaEffectChange(new("held", "plan", "p1", null, "agenda", "all"), "shuffle");
        for (var i = 0; i < 10; ++i)
        {
            List<string> pool = ["first", "second"];
            var position = Table.AgendaEffectChange.InsertPosition(pool.Count, preview: true);
            Assert.Equal(0, position);
            shuffle.ApplyToPool(pool, preview: true);
            Assert.Equal(["plan", "first", "second"], pool);
            pool.RemoveAt(0);
            (shuffle with { ShuffleIndex = 1 }).ApplyToPool(pool, preview: true);
            Assert.Equal(["first", "plan", "second"], pool);
        }
    }

    [Fact]
    public void ReplayEnvironmentUsesRepeatableSeededStream()
    {
        var first = ReplayRandom.CreateSeededRandom("Replay", "repeatable-seed")!;
        var second = ReplayRandom.CreateSeededRandom("Replay", "repeatable-seed")!;

        Assert.Equal(Enumerable.Range(0, 20).Select(_ => first.Next()),
            Enumerable.Range(0, 20).Select(_ => second.Next()));
        Assert.Null(ReplayRandom.CreateSeededRandom("Development", "repeatable-seed"));
        Assert.Null(ReplayRandom.CreateSeededRandom("Replay", " "));
    }

    [Fact]
    public void RestartKeepsNewInstancesAfterSavedCardsWithoutChangingFreshReplayOrder()
    {
        using var database = new SqliteConnection("Data Source=:memory:");
        database.Open();
        var initial = new ReplayInstanceIds(database);
        var first = initial.Next();
        var second = initial.Next();
        var restarted = new ReplayInstanceIds(database);
        var third = restarted.Next();

        Assert.Equal(32, third.Length);
        Assert.True(string.CompareOrdinal(1L.ToString("x32"), first) < 0);
        Assert.True(string.CompareOrdinal(first, second) < 0);
        Assert.True(string.CompareOrdinal(second, third) < 0);
        using var fresh = new SqliteConnection("Data Source=:memory:");
        fresh.Open();
        Assert.Equal(first, new ReplayInstanceIds(fresh).Next());
    }
}

namespace Tactable.Server.Tests;

public sealed class ReplayRandomTests
{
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
}

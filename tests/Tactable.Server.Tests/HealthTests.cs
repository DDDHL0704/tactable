using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Tactable.Server.Tests;

public sealed class HealthTests(WebApplicationFactory<Program> app)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task HealthReturnsBuildVersionAndCommit()
    {
        using var client = app.CreateClient();
        var health = await client.GetFromJsonAsync<Health>("/api/health");

        Assert.NotNull(health);
        Assert.Equal("0.1.0", health.Version);
        Assert.Matches("^[a-f0-9]{40}$", health.Commit);
    }

    [Fact]
    public async Task SignalRHubAcceptsNegotiation()
    {
        using var client = app.CreateClient();
        using var response = await client.PostAsync("/hubs/table/negotiate?negotiateVersion=1", null);
        response.EnsureSuccessStatusCode();
    }

    private sealed record Health(string Version, string Commit);
}

using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Tactable.Server.Tests;

public sealed class HealthTests(TactableApp app)
    : IClassFixture<TactableApp>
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

    [Fact]
    public void SignalRHeartbeatMatchesBrowserTimeouts()
    {
        var options = app.Services.GetRequiredService<IOptions<HubOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(5), options.KeepAliveInterval);
        Assert.Equal(TimeSpan.FromSeconds(15), options.ClientTimeoutInterval);
    }

    private sealed record Health(string Version, string Commit);
}

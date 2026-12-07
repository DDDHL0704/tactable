using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Tactable.Server.Tests;

public sealed class TactableApp : WebApplicationFactory<Program>
{
    private readonly bool ownsDirectory;

    public TactableApp() : this(null) { }

    internal TactableApp(string? dataPath)
    {
        ownsDirectory = dataPath is null;
        DataPath = dataPath ?? Path.Combine(Path.GetTempPath(), "tactable-tests", Guid.NewGuid().ToString("N"));
    }

    public string DataPath { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseEnvironment("Development")
        .UseSetting("Tactable:DataPath", DataPath);

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (ownsDirectory && Directory.Exists(DataPath))
        {
            Directory.Delete(DataPath, recursive: true);
        }
    }
}

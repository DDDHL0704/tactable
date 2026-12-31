using System.Reflection;
using System.Text.Json;
using Tactable.Server;
using Tactable.Server.Campaigns;
using Tactable.Server.Content;
using Tactable.Server.Hubs;
using Tactable.Server.Plans;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

var exporting = args is ["export-package", _, _, ..];
var builder = WebApplication.CreateBuilder(exporting ? args[3..] : args);
builder.Services.AddSignalR(options =>
{
    // 浏览器的 serverTimeoutInMilliseconds 配 15000，keepAliveIntervalInMilliseconds 配 5000。
    options.KeepAliveInterval = TimeSpan.FromSeconds(5);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(15);
});
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ["application/json"];
});
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<PackageStore>();
builder.Services.AddSingleton<AssetStore>();
builder.Services.AddSingleton<PackageFiles>();
builder.Services.AddSingleton<CampaignStore>();
builder.Services.AddSingleton<PlanStore>();
builder.Services.AddSingleton<RoomStore>();
builder.Services.AddSingleton(_ =>
{
    var hooks = new RuleHooks();
    StatusConfirmation.Register(hooks);
    BoardActions.RegisterAttack(hooks);
    BoardActions.RegisterMassivePush(hooks);
    BoardActions.RegisterDoorPush(hooks);
    StoryBatch.Register(hooks);
    FigureConditionHooks.Register(hooks);
    BoardActions.RegisterInteractionHooks(hooks);
    return hooks;
});
builder.Services.AddSingleton<RoomService>();

var app = builder.Build();
if (!exporting && ReplayRandom.Initialize(builder.Environment.EnvironmentName,
    Environment.GetEnvironmentVariable("TACTABLE_REPLAY_SEED"), app.Services.GetRequiredService<Database>()))
    Console.WriteLine("Seeded replay enabled");

var information = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion
    .Split('+', 2);
app.MapGet("/api/health", () => new
{
    Version = information[0],
    Commit = information.Length == 2 ? information[1] : "unknown"
});
var packages = app.Services.GetRequiredService<PackageStore>();
if (exporting)
{
    var package = packages.Get(args[1]) ?? throw new InvalidDataException("找不到内容包");
    using var output = new MemoryStream();
    await app.Services.GetRequiredService<PackageFiles>().Export(package, output, CancellationToken.None);
    await using var file = File.Create(args[2]);
    output.Position = 0;
    await output.CopyToAsync(file);
    return;
}

if (app.Environment.IsDevelopment())
{
    foreach (var id in new[] { "demo", "story-demo" })
    {
        if (packages.Get(id) is not null)
            continue;
        var path = Path.Combine(AppContext.BaseDirectory, "samples", id, "package.json");
        var package = JsonSerializer.Deserialize<PackageDef>(File.ReadAllText(path), Database.Json)!;
        PackageValidation.Validate(package);
        packages.Save(package, seed: true);
    }
}

// 只压缩公开包 JSON，房间里的包快照也是同一份公开内容。战役存档和座位专属数据走各自的接口。
app.UseWhen(context => HttpMethods.IsGet(context.Request.Method)
    && (context.Request.Path.StartsWithSegments("/api/packages")
        || context.Request.Path.StartsWithSegments("/api/rooms", out var room)
        && room.Value!.EndsWith("/package", StringComparison.OrdinalIgnoreCase)),
    branch => branch.UseResponseCompression());
app.MapPackageEndpoints();
app.MapRoomEndpoints();
app.Services.GetRequiredService<CampaignStore>().RepairForcedQueues();
app.Services.GetRequiredService<CampaignStore>().BackfillRecoveryCodes();
app.Services.GetRequiredService<RoomService>();
app.MapCampaignEndpoints();
app.MapPlanEndpoints();
app.MapHub<TableHub>("/hubs/table");

app.Run();

public partial class Program;

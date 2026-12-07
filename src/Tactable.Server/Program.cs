using System.Reflection;
using Tactable.Server.Hubs;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();

var app = builder.Build();

var information = typeof(Program).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion
    .Split('+', 2);
app.MapGet("/api/health", () => new
{
    Version = information[0],
    Commit = information.Length == 2 ? information[1] : "unknown"
});
app.MapHub<TableHub>("/hubs/table");

app.Run();

public partial class Program;

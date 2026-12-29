using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Content;

internal static class PackageEndpoints
{
    private const string RevisionHeader = "X-Package-Revision";

    public static void MapPackageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/packages", (HttpContext context, PackageStore store, IOptions<JsonOptions> json) =>
            CacheableJson(context, store.List(), json.Value.SerializerOptions));
        app.MapGet("/api/packages/{id}", (string id, HttpContext context, PackageStore store, IOptions<JsonOptions> json) =>
        {
            if (store.GetWithRevision(id) is not { } saved)
                return Results.NotFound();
            context.Response.Headers[RevisionHeader] = saved.Revision;
            return CacheableJson(context, PublicPackage(saved.Package), json.Value.SerializerOptions);
        });

        app.MapPut("/api/packages/{id}", async (string id, HttpRequest request, PackageStore store) =>
        {
            try
            {
                var package = await JsonSerializer.DeserializeAsync<PackageDef>(
                    request.Body, Database.Json, request.HttpContext.RequestAborted);
                if (package is null || id != package.Id)
                {
                    return Error("路径和内容包编号必须一致");
                }

                var expectedRevision = request.Headers.TryGetValue(RevisionHeader, out var revision)
                    ? revision.ToString() : null;
                request.HttpContext.Response.Headers[RevisionHeader] = store.SavePublicEdit(package, expectedRevision);
                return Results.Ok(new { package.Id });
            }
            catch (PackageRevisionConflictException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (JsonException)
            {
                return Error("内容包 JSON 格式错误");
            }
            catch (InvalidDataException exception)
            {
                return Error(exception.Message);
            }
        });

        app.MapPost("/api/packages/{id}/assets", async (string id, HttpRequest request,
            PackageStore store, AssetStore assets) =>
        {
            if (!store.Exists(id))
            {
                return Results.NotFound();
            }

            try
            {
                var file = await ReadUpload(request, AssetStore.MaxModelBytes);
                await using var stream = file.OpenReadStream();
                var assetId = await assets.Save(stream, file.Length, request.HttpContext.RequestAborted);
                return Results.Ok(new { assetId, url = $"/api/assets/{assetId}" });
            }
            catch (InvalidDataException exception)
            {
                return Error(exception.Message);
            }
        });

        app.MapPost("/api/packages/import", async (HttpRequest request, PackageStore store, PackageFiles files) =>
        {
            try
            {
                var file = await ReadUpload(request, PackageFiles.MaxArchiveBytes);
                var package = await files.Import(file, request.HttpContext.RequestAborted);
                store.Save(package);
                return Results.Ok(new { package.Id });
            }
            catch (Exception exception) when (exception is InvalidDataException or JsonException or EndOfStreamException
                or OverflowException)
            {
                return Error(exception is InvalidDataException ? exception.Message : "压缩包或内容包格式错误");
            }
        });

        app.MapGet("/api/assets/{assetId}", (string assetId, HttpContext context, AssetStore assets) =>
        {
            if (assets.Find(assetId) is not { } asset)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(asset.Path, asset.ContentType);
        });
    }

    internal static IResult CacheableJson<T>(HttpContext context, T document, JsonSerializerOptions options)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, options);
        // 同一个公开版本的 gzip、Brotli 和原文共用弱 ETag。
        var tag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))}\"", isWeak: true);
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Vary = HeaderNames.AcceptEncoding;
        return Results.Bytes(bytes, "application/json; charset=utf-8", entityTag: tag);
    }

    // 导入读回和编辑仍要保留效果定义。只有对局、战役的玩家下载不发执行规则。
    internal static PackageDef PlayerPackage(PackageDef package,
        Func<Storybook, StoryMission, bool>? showMissionCard = null) =>
        PublicPackage(package, showMissionCard) with { Effects = null };

    internal static PackageDef PublicPackage(PackageDef package,
        Func<Storybook, StoryMission, bool>? showMissionCard = null) => package with
    {
        Storybooks = package.Storybooks.Select(book => book with
        {
            Flow = null, Opening = null,
            Missions = book.Missions.Select(mission => mission.CardDefId is null || showMissionCard?.Invoke(book, mission) == true
                ? mission : mission with { CardDefId = null }).ToArray()
        }).ToArray(),
        Maps = StoryMapReveal.PublicMaps(package),
        Scenarios = package.Scenarios.Select(scenario => scenario with
        {
            HasScript = scenario.Script is not null,
            Script = null,
            Tokens = scenario.Script is null
                ? scenario.Tokens.Select(token => token.FaceUp == false ? HideFace(token) : token).ToArray()
                : scenario.Tokens.Where(token => token.Audience is null or "all")
                    .Select(token => token.FaceUp == false ? HideFace(token)
                        : token with { Ref = null, AttackTargetRef = null }).ToArray()
        }).ToArray()
    };

    private static ScenarioToken HideFace(ScenarioToken token) =>
        token with { DefId = null!, Ref = null, Attackable = default };

    internal static bool IsPublicToken(ScenarioToken token) => token.FaceUp != false && token.Audience is null or "all";

    private static async Task<IFormFile> ReadUpload(HttpRequest request, int maxBytes)
    {
        if (!request.HasFormContentType)
        {
            throw new InvalidDataException("请用 multipart/form-data 上传一个文件");
        }

        var form = await request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = maxBytes },
            request.HttpContext.RequestAborted);
        if (form.Files.Count != 1)
        {
            throw new InvalidDataException("每次上传一个文件");
        }

        return form.Files[0];
    }

    private static IResult Error(string message) => Results.BadRequest(new { error = message });
}

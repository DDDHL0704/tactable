using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class PackageTests(TactableApp app) : IClassFixture<TactableApp>
{
    private static readonly byte[] Image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jHRsAAAAASUVORK5CYII=");

    [Fact]
    public async Task DemoHasFullSetsAndPackageCanBeReplaced()
    {
        using var client = app.CreateClient();
        var demo = await client.GetFromJsonAsync<PackageDef>("/api/packages/demo");
        Assert.NotNull(demo);
        Assert.Empty(demo.Tiles);
        Assert.All(demo.Maps, map => Assert.Empty(map.Images));
        Assert.Equal(3, demo.Dice.Length);
        Assert.Equal(2, demo.Scenarios.Length);
        Assert.All(demo.Units.GroupBy(unit => unit.Side), side => Assert.Equal(4, side.Count()));
        Assert.All(demo.Cards.GroupBy(card => card.Side), side => Assert.Equal(15, side.Count()));

        var package = demo with { Id = "example", Version = 2 };
        using var create = await client.PutAsJsonAsync("/api/packages/example", package);
        create.EnsureSuccessStatusCode();
        using var replace = await client.PutAsJsonAsync("/api/packages/example", package with { Name = "新名称" });
        replace.EnsureSuccessStatusCode();
        var listed = await client.GetFromJsonAsync<PackageDef>("/api/packages/example");
        Assert.Equal("新名称", listed?.Name);
    }

    [Fact]
    public async Task PutAndGetPreserveTileLibraryAndMapImages()
    {
        using var client = app.CreateClient();
        var package = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "mapped-tiles";
        package["tiles"] = JsonNode.Parse("""
            [{"id":"tile-1","name":"装卸区","assetId":"cab1","w":4.5,"h":3}]
            """);
        var images = JsonNode.Parse("""
            [
              {"assetId":"cab1","x":-0.25,"y":2.5,"w":4.5,"h":3,"rotation":270,"opacity":0.6},
              {"assetId":"cab1","x":5,"y":1,"w":2,"h":2}
            ]
            """);
        package["maps"]![0]!["images"] = images;

        using var saved = await client.PutAsJsonAsync("/api/packages/mapped-tiles", package);
        saved.EnsureSuccessStatusCode();
        var loaded = (await client.GetFromJsonAsync<JsonObject>("/api/packages/mapped-tiles"))!;
        Assert.True(JsonNode.DeepEquals(package["tiles"], loaded["tiles"]));
        Assert.True(JsonNode.DeepEquals(images, loaded["maps"]![0]!["images"]));
    }

    [Fact]
    public async Task ImportsImagesAndServesFilesWithStableCacheHeaders()
    {
        using var client = app.CreateClient();
        var demo = (await client.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with
        {
            Id = "imported",
            Units = [demo.Units[0] with { Image = "assets/figure.png" }],
            Tiles = [new("tile-1", "装卸区", "assets/figure.png", 3, 4)],
            Maps = [demo.Maps[0] with
            {
                Background = new("assets/figure.png", 0, 0, 12, 10, 1),
                Images = [new("assets/figure.png", 1, 2, 4, 3, 90, 0.5)]
            }]
        };

        using var archiveBytes = new MemoryStream();
        using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var document = archive.CreateEntry("package.json").Open())
            {
                await System.Text.Json.JsonSerializer.SerializeAsync(document, package,
                    new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            }

            await using var image = archive.CreateEntry("assets/figure.png").Open();
            await image.WriteAsync(Image);
        }

        using var archiveForm = Form(archiveBytes.ToArray(), "package.zip");
        using var import = await client.PostAsync("/api/packages/import", archiveForm);
        import.EnsureSuccessStatusCode();
        var imported = (await client.GetFromJsonAsync<PackageDef>("/api/packages/imported"))!;
        var assetId = imported.Units[0].Image;
        Assert.NotNull(assetId);
        Assert.Equal(assetId, imported.Maps[0].Background!.AssetId);
        Assert.Equal(package.Tiles[0] with { AssetId = assetId }, Assert.Single(imported.Tiles));
        Assert.Equal(package.Maps[0].Images[0] with { AssetId = assetId }, Assert.Single(imported.Maps[0].Images));

        using var imageForm = Form(Image, "figure.png");
        using var upload = await client.PostAsync("/api/packages/imported/assets", imageForm);
        upload.EnsureSuccessStatusCode();
        var uploadResult = (await upload.Content.ReadFromJsonAsync<Upload>())!;
        Assert.Equal(assetId, uploadResult.AssetId);
        using var asset = await client.GetAsync(uploadResult.Url);
        Assert.Equal("image/png", asset.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TimeSpan.FromDays(365), asset.Headers.CacheControl?.MaxAge);
        Assert.Equal(Image, await asset.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task RejectsBadArchiveAndDoesNotServeUnknownAssets()
    {
        using var client = app.CreateClient();
        using var form = Form([1, 2, 3], "bad.zip");
        using var response = await client.PostAsync("/api/packages/import", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var missing = await client.GetAsync("/api/assets/not-an-id");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    private static MultipartFormDataContent Form(byte[] bytes, string name)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", name);
        return form;
    }

    private sealed record Upload(string AssetId, string Url);
}

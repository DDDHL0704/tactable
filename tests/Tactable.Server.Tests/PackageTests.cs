using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Tactable.Server.Content;

namespace Tactable.Server.Tests;

public sealed class PackageTests(TactableApp app) : IClassFixture<TactableApp>
{
    private static readonly byte[] Image = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jHRsAAAAASUVORK5CYII=");

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    public async Task PackageDownloadSupportsCompressionAndRevalidation(string encoding)
    {
        using var client = app.CreateClient();
        var demo = (await client.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with { Id = $"cache-{encoding}", NameZh = "补给路线" };
        var path = $"/api/packages/{package.Id}";
        using var saved = await client.PutAsJsonAsync(path, package);
        saved.EnsureSuccessStatusCode();

        var identity = await client.GetByteArrayAsync(path);
        using var first = new HttpRequestMessage(HttpMethod.Get, path);
        first.Headers.AcceptEncoding.ParseAdd(encoding);
        using var downloaded = await client.SendAsync(first);
        downloaded.EnsureSuccessStatusCode();
        Assert.Equal(encoding, Assert.Single(downloaded.Content.Headers.ContentEncoding));
        Assert.Contains("Accept-Encoding", downloaded.Headers.Vary);
        Assert.True(downloaded.Headers.CacheControl?.NoCache);
        var tag = downloaded.Headers.ETag;
        Assert.True(tag?.IsWeak);
        await using var compressed = await downloaded.Content.ReadAsStreamAsync();
        await using Stream decoded = encoding == "gzip" ? new GZipStream(compressed, CompressionMode.Decompress)
            : new BrotliStream(compressed, CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        await decoded.CopyToAsync(bytes);
        Assert.Equal(identity, bytes.ToArray());

        async Task<HttpResponseMessage> Revalidate()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.IfNoneMatch.Add(tag!);
            return await client.SendAsync(request);
        }

        using var cached = await Revalidate();
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
        Assert.Equal(tag, cached.Headers.ETag);
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync());
        using var updated = await client.PutAsJsonAsync(path, package with { NameZh = "新补给路线" });
        updated.EnsureSuccessStatusCode();
        using var refreshed = await Revalidate();
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.NotEqual(tag, refreshed.Headers.ETag);
        Assert.Equal("新补给路线", (await refreshed.Content.ReadFromJsonAsync<PackageDef>())!.NameZh);
    }

    [Fact]
    public async Task DemoHasFullSetsAndPackageCanBeReplaced()
    {
        using var client = app.CreateClient();
        var demo = await client.GetFromJsonAsync<PackageDef>("/api/packages/demo");
        Assert.NotNull(demo);
        Assert.Empty(demo.Tiles);
        Assert.All(demo.Maps, map => Assert.Empty(map.Images));
        var legacy = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        Assert.False(legacy["units"]![0]!.AsObject().ContainsKey("model"));
        Assert.False(legacy["tokens"]![0]!.AsObject().ContainsKey("model"));
        Assert.Equal(3, demo.Dice.Length);
        Assert.Equal(2, demo.Scenarios.Length);
        Assert.All(demo.Units.GroupBy(unit => unit.Side), side => Assert.Equal(4, side.Count()));
        Assert.All(demo.Cards.GroupBy(card => card.Side), side => Assert.Equal(15, side.Count()));

        var package = demo with { Id = "example", Version = 2 };
        using var create = await client.PutAsJsonAsync("/api/packages/example", package);
        create.EnsureSuccessStatusCode();
        using var replace = await client.PutAsJsonAsync("/api/packages/example", package with { Version = 3, Name = "新名称" });
        replace.EnsureSuccessStatusCode();
        var listed = await client.GetFromJsonAsync<PackageDef>("/api/packages/example");
        Assert.Equal("新名称", listed?.Name);
    }

    [Fact]
    public async Task ImportPreservesUnitCardIdAndOmitsUnsetValues()
    {
        using var client = app.CreateClient();
        var package = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "unit-card-id";
        var units = package["units"]!.AsArray();
        var cardId = (string)package["cards"]![0]!["id"]!;
        units[0]!["cardId"] = cardId;
        units[1]!["cardId"] = " ";
        units[2]!["cardId"] = null;

        using var imported = await StoryDataTests.Import(client, package);
        imported.EnsureSuccessStatusCode();
        var loaded = (await client.GetFromJsonAsync<JsonObject>("/api/packages/unit-card-id"))!;
        var loadedUnits = loaded["units"]!.AsArray();
        Assert.Equal(cardId, (string?)loadedUnits[0]!["cardId"]);
        Assert.All(loadedUnits.Skip(1), unit => Assert.False(unit!.AsObject().ContainsKey("cardId")));
    }

    [Fact]
    public async Task ImportRejectsUnitCardIdMissingFromThePackage()
    {
        using var client = app.CreateClient();
        var package = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "unit-card-id-missing";
        var unit = package["units"]![0]!;
        unit["cardId"] = "missing-card";

        using var rejected = await StoryDataTests.Import(client, package);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var error = await rejected.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal($"单位 {(string?)unit["id"]} 找不到卡牌定义 missing-card", (string?)error?["error"]);
    }

    [Fact]
    public async Task PackageEditRejectsStaleRevisionAfterAnotherEditOrZipImport()
    {
        using var client = app.CreateClient();
        const string path = "/api/packages/edit-revision";
        const string header = "X-Package-Revision";
        var demo = (await client.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with { Id = "edit-revision" };
        using var created = await client.PutAsJsonAsync(path, package);
        created.EnsureSuccessStatusCode();
        using var loaded = await client.GetAsync(path);
        var original = Assert.Single(loaded.Headers.GetValues(header));
        Assert.Equal(original, Assert.Single(created.Headers.GetValues(header)));

        var next = package with { Version = package.Version + 1 };
        using var saved = await Save(next with { Name = "甲页保存" }, original);
        saved.EnsureSuccessStatusCode();
        var revision = Assert.Single(saved.Headers.GetValues(header));
        Assert.NotEqual(original, revision);
        using var staleTab = await Save(next with { Name = "乙页草稿" }, original);
        Assert.Equal(HttpStatusCode.Conflict, staleTab.StatusCode);
        Assert.Equal("甲页保存", (await client.GetFromJsonAsync<PackageDef>(path))?.Name);

        var replacement = JsonSerializer.SerializeToNode(next with { Name = "ZIP 更新" },
            JsonSerializerOptions.Web)!.AsObject();
        using var imported = await StoryDataTests.Import(client, replacement);
        imported.EnsureSuccessStatusCode();
        using var staleAfterImport = await Save(next with { Version = next.Version + 1, Name = "旧草稿" }, revision);
        Assert.Equal(HttpStatusCode.Conflict, staleAfterImport.StatusCode);
        var error = await staleAfterImport.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("内容包已更新，请先刷新后再保存", error?["error"]?.GetValue<string>());
        Assert.Equal("ZIP 更新", (await client.GetFromJsonAsync<PackageDef>(path))?.Name);

        async Task<HttpResponseMessage> Save(PackageDef edit, string baseRevision)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(edit) };
            request.Headers.Add(header, baseRevision);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public async Task PutAndGetPreserveAllChineseFields()
    {
        using var client = app.CreateClient();
        var package = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "localized-put";
        AddChineseFields(package);

        using var saved = await client.PutAsJsonAsync("/api/packages/localized-put", package);
        saved.EnsureSuccessStatusCode();
        var loaded = (await client.GetFromJsonAsync<JsonObject>("/api/packages/localized-put"))!;
        AssertChineseFields(loaded);
    }

    [Theory]
    [InlineData("巡逻任务包")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task ListIncludesOnlyNonBlankChineseNames(string? nameZh)
    {
        using var client = app.CreateClient();
        var demo = (await client.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with { Id = "list-test", Name = "Patrol Pack", NameZh = nameZh };
        using var saved = await client.PutAsJsonAsync("/api/packages/list-test", package);
        saved.EnsureSuccessStatusCode();

        var packages = (await client.GetFromJsonAsync<JsonObject[]>("/api/packages"))!;
        var listed = Assert.Single(packages, item => item["id"]!.GetValue<string>() == package.Id);
        Assert.Equal(package.Name, listed["name"]!.GetValue<string>());
        Assert.Equal(package.Version, listed["version"]!.GetValue<int>());
        if (string.IsNullOrWhiteSpace(nameZh))
            Assert.False(listed.ContainsKey("nameZh"));
        else
            Assert.Equal(nameZh, listed["nameZh"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOmitsMissingAndNullChineseFields(bool writeNull)
    {
        using var client = app.CreateClient();
        var package = (await client.GetFromJsonAsync<JsonObject>("/api/packages/demo"))!;
        package["id"] = "legacy-package";
        foreach (var (definition, property, _) in ChineseFields(package))
        {
            if (writeNull)
            {
                definition[property] = null;
            }
            else
            {
                definition.Remove(property);
            }
        }

        using var saved = await client.PutAsJsonAsync("/api/packages/legacy-package", package);
        saved.EnsureSuccessStatusCode();
        var loaded = (await client.GetFromJsonAsync<JsonObject>("/api/packages/legacy-package"))!;
        foreach (var (definition, property, _) in ChineseFields(loaded))
        {
            Assert.False(definition.ContainsKey(property));
        }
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
    public async Task ImportsImagesAndModelsAndServesFilesWithStableCacheHeaders()
    {
        using var client = app.CreateClient();
        var demo = (await client.GetFromJsonAsync<PackageDef>("/api/packages/demo"))!;
        var package = demo with
        {
            Id = "imported",
            Units = [demo.Units[0] with { Image = "assets/figure.png", Model = "assets/figure.glb" }],
            Tiles = [new("tile-1", "装卸区", "assets/figure.png", 3, 4)],
            Maps = [demo.Maps[0] with
            {
                Background = new("assets/figure.png", 0, 0, 12, 10, 1),
                Images = [new("assets/figure.png", 1, 2, 4, 3, 90, 0.5)]
            }]
        };
        var document = JsonSerializer.SerializeToNode(package, JsonSerializerOptions.Web)!.AsObject();
        AddChineseFields(document);
        document["cards"]![0]!["image"] = "assets/figure.png";
        document["tokens"]![0]!["image"] = "assets/figure.png";
        document["tokens"]![0]!["model"] = "assets/figure.glb";
        document["tokens"]![0]!["backImage"] = "assets/figure.png";
        document["tokens"]![0]!["backColor"] = "#234567";

        var glb = Glb();
        using var archiveBytes = new MemoryStream();
        using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var entry = archive.CreateEntry("package.json").Open())
            {
                await JsonSerializer.SerializeAsync(entry, document, JsonSerializerOptions.Web);
            }

            await using (var image = archive.CreateEntry("assets/figure.png").Open())
            {
                await image.WriteAsync(Image);
            }

            await using var model = archive.CreateEntry("assets/figure.glb").Open();
            await model.WriteAsync(glb);
        }

        using var archiveForm = Form(archiveBytes.ToArray(), "package.zip");
        using var import = await client.PostAsync("/api/packages/import", archiveForm);
        import.EnsureSuccessStatusCode();
        var loaded = (await client.GetFromJsonAsync<JsonObject>("/api/packages/imported"))!;
        AssertChineseFields(loaded);
        var imported = loaded.Deserialize<PackageDef>(JsonSerializerOptions.Web)!;
        var assetId = imported.Units[0].Image;
        Assert.NotNull(assetId);
        Assert.Equal(assetId, imported.Cards[0].Image);
        Assert.Equal(assetId, imported.Tokens[0].Image);
        Assert.Equal(assetId, imported.Tokens[0].BackImage);
        Assert.Equal("#234567", imported.Tokens[0].BackColor);

        using var exported = new MemoryStream();
        await app.Services.GetRequiredService<PackageFiles>().Export(imported, exported, CancellationToken.None);
        using var exportZip = new ZipArchive(exported, ZipArchiveMode.Read, leaveOpen: true);
        using var exportDocument = exportZip.GetEntry("package.json")!.Open();
        var exportedToken = JsonNode.Parse(exportDocument)!["tokens"]![0]!;
        var backImagePath = (string)exportedToken["backImage"]!;
        Assert.StartsWith("assets/", backImagePath);
        Assert.NotNull(exportZip.GetEntry(backImagePath));
        Assert.Equal("#234567", (string?)exportedToken["backColor"]);
        Assert.Equal(assetId, imported.Maps[0].Background!.AssetId);
        Assert.Equal(package.Tiles[0] with { AssetId = assetId }, Assert.Single(imported.Tiles));
        Assert.Equal(package.Maps[0].Images[0] with { AssetId = assetId }, Assert.Single(imported.Maps[0].Images));
        var modelId = imported.Units[0].Model;
        Assert.NotNull(modelId);
        Assert.EndsWith(".glb", modelId);
        Assert.Equal(modelId, imported.Tokens[0].Model);
        using var modelAsset = await client.GetAsync($"/api/assets/{modelId}");
        modelAsset.EnsureSuccessStatusCode();
        Assert.Equal("model/gltf-binary", modelAsset.Content.Headers.ContentType?.MediaType);
        Assert.Equal(glb, await modelAsset.Content.ReadAsByteArrayAsync());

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
    public async Task AssetUploadChecksTheRequestedPackageEvenWhenTheAssetAlreadyExists()
    {
        using var client = app.CreateClient();
        using var form = Form(Image, "figure.png");
        using var uploaded = await client.PostAsync("/api/packages/demo/assets", form);
        uploaded.EnsureSuccessStatusCode();

        using var duplicate = Form(Image, "figure.png");
        using var missing = await client.PostAsync("/api/packages/missing-package/assets", duplicate);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task UploadRecognizesGlbByHeaderAndServesIt()
    {
        using var client = app.CreateClient();
        var glb = Glb();
        using var form = Form(glb, "figure.bin");
        using var uploaded = await client.PostAsync("/api/packages/demo/assets", form);
        uploaded.EnsureSuccessStatusCode();
        var result = (await uploaded.Content.ReadFromJsonAsync<Upload>())!;
        Assert.EndsWith(".glb", result.AssetId);

        using var asset = await client.GetAsync(result.Url);
        asset.EnsureSuccessStatusCode();
        Assert.Equal("model/gltf-binary", asset.Content.Headers.ContentType?.MediaType);
        Assert.Equal(glb, await asset.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadRejectsFakeGlbAndWrongVersion(bool wrongVersion)
    {
        using var client = app.CreateClient();
        var bytes = wrongVersion ? Glb(version: 1) : "plain text"u8.ToArray();
        using var form = Form(bytes, "fake.glb");
        using var uploaded = await client.PostAsync("/api/packages/demo/assets", form);
        Assert.Equal(HttpStatusCode.BadRequest, uploaded.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadRejectsAssetsOverTheirTypeLimit(bool model)
    {
        using var client = app.CreateClient();
        var header = model ? Glb() : Image;
        var bytes = new byte[(model ? 16 : 8) * 1024 * 1024 + 1];
        header.CopyTo(bytes, 0);
        if (model)
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length);
        using var form = Form(bytes, model ? "large.glb" : "large.png");
        using var uploaded = await client.PostAsync("/api/packages/demo/assets", form);
        Assert.Equal(HttpStatusCode.BadRequest, uploaded.StatusCode);
    }

    [Fact]
    public async Task RejectsBadArchiveAndDoesNotServeUnknownAssets()
    {
        using var client = app.CreateClient();
        using var form = Form([1, 2, 3], "bad.zip");
        using var response = await client.PostAsync("/api/packages/import", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("ZIP", await response.Content.ReadAsStringAsync());
        using var missing = await client.GetAsync("/api/assets/not-an-id");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ImportReturnsChineseErrorForNonZipData()
    {
        using var client = app.CreateClient();
        using var form = Form("This file contains plain text instead of an archive."u8.ToArray(), "package.zip");
        using var response = await client.PostAsync("/api/packages/import", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("不是有效的 ZIP 文件", body?["error"]?.GetValue<string>());
    }

    private static (JsonObject Definition, string Property, string Value)[] ChineseFields(JsonObject package) =>
    [
        (package, "nameZh", "巡逻任务包"),
        (package["dice"]![0]!.AsObject(), "nameZh", "攻击骰"),
        (package["conditions"]![0]!.AsObject(), "nameZh", "整备中"),
        (package["conditions"]![0]!.AsObject(), "textZh", "回合结束时移除此状态。"),
        (package["units"]![0]!.AsObject(), "nameZh", "巡逻员"),
        (package["units"]![0]!.AsObject(), "textZh", "巡逻员可以移动一格。"),
        (package["units"]![0]!["surges"]![0]!.AsObject(), "textZh", "恢复一点体力。"),
        (package["cards"]![0]!.AsObject(), "nameZh", "紧急补给"),
        (package["cards"]![0]!.AsObject(), "textZh", "选择一名友方单位。\n该单位恢复一点体力。"),
        (package["tokens"]![0]!.AsObject(), "nameZh", "急救箱"),
        (package["maps"]![0]!.AsObject(), "nameZh", "前哨仓库"),
        (package["scenarios"]![0]!.AsObject(), "nameZh", "仓库巡视")
    ];

    private static void AddChineseFields(JsonObject package)
    {
        foreach (var (definition, property, value) in ChineseFields(package))
        {
            definition[property] = value;
        }
    }

    private static void AssertChineseFields(JsonObject package)
    {
        foreach (var (definition, property, value) in ChineseFields(package))
        {
            Assert.Equal(value, definition[property]?.GetValue<string>());
        }
    }

    private static MultipartFormDataContent Form(byte[] bytes, string name)
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", name);
        return form;
    }

    private static byte[] Glb(int version = 2)
    {
        var json = """{"asset":{"version":"2.0"}} """u8;
        var bytes = new byte[20 + json.Length];
        "glTF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), version);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), json.Length);
        "JSON"u8.CopyTo(bytes.AsSpan(16));
        json.CopyTo(bytes.AsSpan(20));
        return bytes;
    }

    private sealed record Upload(string AssetId, string Url);
}

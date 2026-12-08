using System.IO.Compression;
using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal sealed class PackageFiles(AssetStore assets)
{
    public const int MaxArchiveBytes = 24 * 1024 * 1024;
    private const int MaxJsonBytes = 2 * 1024 * 1024;

    public async Task<PackageDef> Import(IFormFile upload, CancellationToken cancellationToken)
    {
        PackageValidation.Require(upload.Length <= MaxArchiveBytes, "压缩包超过 24 MiB");
        PackageValidation.Require(upload.Length >= 22, "压缩包格式错误");
        await using var stream = upload.OpenReadStream();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            PackageValidation.Require(entries.TryAdd(entry.FullName, entry), "压缩包里有重复路径");
        }

        PackageValidation.Require(entries.Count <= 1024 && archive.Entries.Sum(entry => entry.Length) <= 48L * 1024 * 1024,
            "压缩包解开后过大");
        if (!entries.TryGetValue("package.json", out var packageEntry))
        {
            throw new InvalidDataException("压缩包根目录缺少 package.json");
        }

        await using var packageStream = packageEntry.Open();
        var json = await Read(packageStream, packageEntry.Length, MaxJsonBytes, cancellationToken);
        var package = JsonSerializer.Deserialize<PackageDef>(json, Database.Json)
            ?? throw new InvalidDataException("内容包不能为空");

        PackageValidation.Validate(package);
        var imported = new Dictionary<(string Path, AssetKind Kind), string>();
        // zip 中的路径只用于索引，不用于文件系统。
        async Task<string?> ImportAsset(string? path, AssetKind kind = AssetKind.Image)
        {
            if (string.IsNullOrEmpty(path))
            {
                return kind == AssetKind.Model ? null : path;
            }

            var key = (path, kind);
            if (!imported.TryGetValue(key, out var id))
            {
                if (!path.StartsWith("assets/", StringComparison.Ordinal)
                    || path.Split('/').Any(segment => segment is "." or ".." or "")
                    || !entries.TryGetValue(path, out var asset))
                {
                    throw new InvalidDataException($"压缩包里找不到资源 {path}");
                }

                await using var assetStream = asset.Open();
                id = await assets.Save(assetStream, asset.Length, cancellationToken, kind);
                imported.Add(key, id);
            }

            return id;
        }

        for (var i = 0; i < package.Units.Length; i++)
        {
            var unit = package.Units[i];
            package.Units[i] = unit with
            {
                Image = await ImportAsset(unit.Image),
                Model = await ImportAsset(unit.Model, AssetKind.Model)
            };
        }

        for (var i = 0; i < package.Cards.Length; i++)
        {
            var card = package.Cards[i];
            package.Cards[i] = card with { Image = await ImportAsset(card.Image) };
        }

        for (var i = 0; i < package.Tokens.Length; i++)
        {
            var token = package.Tokens[i];
            package.Tokens[i] = token with
            {
                Image = await ImportAsset(token.Image),
                Model = await ImportAsset(token.Model, AssetKind.Model)
            };
        }

        for (var i = 0; i < package.Tiles.Length; i++)
        {
            var tile = package.Tiles[i];
            var id = await ImportAsset(tile.AssetId);
            PackageValidation.Require(!string.IsNullOrEmpty(id), "板块贴图库缺少图片路径");
            package.Tiles[i] = tile with { AssetId = id! };
        }

        for (var i = 0; i < package.Maps.Length; i++)
        {
            var map = package.Maps[i];
            for (var imageIndex = 0; imageIndex < map.Images.Length; imageIndex++)
            {
                var image = map.Images[imageIndex];
                var id = await ImportAsset(image.AssetId);
                PackageValidation.Require(!string.IsNullOrEmpty(id), "地图贴图缺少图片路径");
                map.Images[imageIndex] = image with { AssetId = id! };
            }

            if (map.Background is { } background)
            {
                var id = await ImportAsset(background.AssetId);
                PackageValidation.Require(!string.IsNullOrEmpty(id), "地图背景缺少图片路径");
                package.Maps[i] = map with { Background = background with { AssetId = id! } };
            }
        }

        return package;
    }

    internal static async Task<byte[]> Read(Stream stream, long length, int maxBytes, CancellationToken cancellationToken)
    {
        PackageValidation.Require(length > 0 && length <= maxBytes, "文件为空或超过大小上限");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        PackageValidation.Require(await stream.ReadAsync(new byte[1], cancellationToken) == 0, "文件大小无效");
        return bytes;
    }
}

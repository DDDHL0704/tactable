using System.IO.Compression;
using System.Text.Json;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal sealed class PackageFiles(AssetStore assets)
{
    public const int MaxArchiveBytes = 24 * 1024 * 1024;
    private const int MaxJsonBytes = 8 * 1024 * 1024;

    public async Task<PackageDef> Import(IFormFile upload, CancellationToken cancellationToken)
    {
        PackageValidation.Require(upload.Length <= MaxArchiveBytes, "压缩包超过 24 MiB");
        PackageValidation.Require(upload.Length >= 22, "不是 ZIP 文件或压缩包格式错误");
        await using var stream = upload.OpenReadStream();
        using var archive = OpenArchive(stream);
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

        return await MapAssets(package, ImportAsset, cancellationToken);
    }

    private static ZipArchive OpenArchive(Stream stream)
    {
        try
        {
            return new ZipArchive(stream, ZipArchiveMode.Read);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("不是有效的 ZIP 文件", exception);
        }
    }

    public async Task Export(PackageDef package, Stream output, CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var exported = new HashSet<string>();
        async Task<string?> ExportAsset(string? id, AssetKind kind)
        {
            if (string.IsNullOrEmpty(id))
                return id;
            var path = $"assets/{id}";
            if (exported.Add(id))
            {
                var asset = assets.Find(id) ?? throw new InvalidDataException($"找不到资源 {id}");
                await using var source = File.OpenRead(asset.Path);
                await using var target = archive.CreateEntry(path).Open();
                await source.CopyToAsync(target, cancellationToken);
            }

            return path;
        }

        var document = await MapAssets(package, ExportAsset, cancellationToken);
        await using var stream = archive.CreateEntry("package.json").Open();
        await JsonSerializer.SerializeAsync(stream, document, Database.Json, cancellationToken);
    }

    private static async Task<PackageDef> MapAssets(PackageDef package,
        Func<string?, AssetKind, Task<string?>> resolve, CancellationToken cancellationToken)
    {
        Task<string?> Image(string? path) => resolve(path, AssetKind.Image);
        async Task<string> RequiredImage(string path)
        {
            var id = await Image(path);
            PackageValidation.Require(!string.IsNullOrEmpty(id), "地图或板块缺少图片");
            return id!;
        }
        Task<string?> Model(string? path) => resolve(path, AssetKind.Model);
        async Task<T[]> Map<T>(T[] source, Func<T, Task<T>> convert)
        {
            var result = new T[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result[i] = await convert(source[i]);
            }
            return result;
        }

        async Task<Stories.StorySide> Side(Stories.StorySide side) => side with
        {
            Emblem = await Image(side.Emblem), Background = await Image(side.Background)
        };

        async Task<MapDef> ResolveMap(MapDef map) => map with
        {
            Images = await Map(map.Images, async image => image with { AssetId = await RequiredImage(image.AssetId) }),
            Background = map.Background is { } background ? background with { AssetId = await RequiredImage(background.AssetId) } : null
        };

        return package with
        {
            Units = await Map(package.Units, async unit => unit with { Image = await Image(unit.Image), Model = await Model(unit.Model) }),
            Cards = await Map(package.Cards, async card => card with { Image = await Image(card.Image) }),
            Tokens = await Map(package.Tokens, async token => token with
            {
                Image = await Image(token.Image),
                BackImage = await Image(token.BackImage),
                Model = await Model(token.Model)
            }),
            Tiles = await Map(package.Tiles, async tile => tile with { AssetId = await RequiredImage(tile.AssetId) }),
            Maps = await Map(package.Maps, ResolveMap),
            Scenarios = await Map(package.Scenarios, async scenario =>
                scenario.Script is { MapStages: { } stages } script ? scenario with
                {
                    Script = script with
                    {
                        MapStages = await Map(stages, async stage => stage with { Map = await ResolveMap(stage.Map) })
                    }
                } : scenario),
            Storybooks = await Map(package.Storybooks, async book => book with
            {
                Background = await Image(book.Background),
                Sides = new(await Side(book.Sides.P1), await Side(book.Sides.P2))
            })
        };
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

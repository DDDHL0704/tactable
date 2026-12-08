using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal enum AssetKind { Image, Model }

internal sealed partial class AssetStore(Database database)
{
    public const int MaxImageBytes = 8 * 1024 * 1024;
    public const int MaxModelBytes = 16 * 1024 * 1024;
    private readonly string directory = Path.Combine(database.DataPath, "assets");

    [GeneratedRegex(@"\A[0-9a-f]{64}\.(png|jpg|gif|webp|glb)\z")]
    private static partial Regex AssetId();

    public (string Path, string ContentType)? Find(string id)
    {
        if (!AssetId().IsMatch(id))
        {
            return null;
        }

        var path = Path.Combine(directory, id);
        return File.Exists(path) ? (path, Path.GetExtension(id) switch
        {
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".glb" => "model/gltf-binary",
            _ => "image/webp"
        }) : null;
    }

    public async Task<string> Save(Stream stream, long length, CancellationToken cancellationToken,
        AssetKind? expectedKind = null)
    {
        var maxBytes = expectedKind == AssetKind.Image ? MaxImageBytes : MaxModelBytes;
        var bytes = await PackageFiles.Read(stream, length, maxBytes, cancellationToken);
        var extension = DetectExtension(bytes);
        var kind = extension == ".glb" ? AssetKind.Model : AssetKind.Image;
        PackageValidation.Require(expectedKind is null || expectedKind == kind,
            expectedKind == AssetKind.Model ? "模型须为 GLB 2.0" : "图片字段须使用图片资源");
        PackageValidation.Require(kind != AssetKind.Image || bytes.Length <= MaxImageBytes, "图片超过 8 MiB");
        var id = Convert.ToHexStringLower(SHA256.HashData(bytes)) + extension;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, id);
        if (!File.Exists(path))
        {
            var temp = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        return id;
    }

    private static string DetectExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("glTF"u8))
        {
            PackageValidation.Require(bytes.Length >= 12
                && BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) == 2
                && BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]) == bytes.Length,
                "GLB 文件头格式错误或版本不是 2");
            return ".glb";
        }

        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ".png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 }))
            return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return ".gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return ".webp";
        throw new InvalidDataException("资源格式须为 PNG、JPEG、GIF、WebP 或 GLB 2.0");
    }
}

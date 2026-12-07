using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal sealed partial class AssetStore(Database database)
{
    public const int MaxImageBytes = 8 * 1024 * 1024;
    private readonly string directory = Path.Combine(database.DataPath, "assets");

    [GeneratedRegex(@"\A[0-9a-f]{64}\.(png|jpg|gif|webp)\z")]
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
            _ => "image/webp"
        }) : null;
    }

    public async Task<string> Save(Stream stream, long length, CancellationToken cancellationToken)
    {
        var bytes = await PackageFiles.Read(stream, length, MaxImageBytes, cancellationToken);
        var extension = ImageExtension(bytes);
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

    private static string ImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ".png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 }))
            return ".jpg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
            return ".gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return ".webp";
        throw new InvalidDataException("图片格式须为 PNG、JPEG、GIF 或 WebP");
    }
}

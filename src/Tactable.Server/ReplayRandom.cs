using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Tactable.Server;

internal static class ReplayRandom
{
    private static readonly object Gate = new();
    private static Random? seeded;
    private static long nextId;

    internal static bool Initialize(string environment, string? seed)
    {
        var random = CreateSeededRandom(environment, seed);
        if (random is null) return false;
        seeded = random;
        return true;
    }

    // Instance IDs break ties in target ordering. Keep their counter separate from gameplay draws.
    public static string NewInstanceId() => seeded is null ? Guid.NewGuid().ToString("N")
        : Interlocked.Increment(ref nextId).ToString("x32", CultureInfo.InvariantCulture);

    public static int GetInt32(int exclusiveMax)
    {
        if (seeded is null)
            return RandomNumberGenerator.GetInt32(exclusiveMax);

        lock (Gate)
            return seeded.Next(exclusiveMax);
    }

    public static byte[] GetBytes(int count)
    {
        var bytes = new byte[count];
        if (seeded is null)
            RandomNumberGenerator.Fill(bytes);
        else
            lock (Gate)
                seeded.NextBytes(bytes);
        return bytes;
    }

    public static int Next(int exclusiveMax)
    {
        if (seeded is null)
            return Random.Shared.Next(exclusiveMax);

        lock (Gate)
            return seeded.Next(exclusiveMax);
    }

    public static void Shuffle<T>(T[] values)
    {
        if (seeded is null)
        {
            Random.Shared.Shuffle(values);
            return;
        }

        lock (Gate)
            seeded.Shuffle(values);
    }

    internal static Random? CreateSeededRandom(string environment, string? seed)
    {
        if (environment != "Replay" || string.IsNullOrWhiteSpace(seed))
            return null;

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Random(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(hash));
    }
}

using Microsoft.Data.Sqlite;
using Tactable.Server.Storage;
using System.Security.Cryptography;
using System.Text;

namespace Tactable.Server;

internal static class ReplayRandom
{
    private static readonly object Gate = new();
    private static Random? seeded;
    private static ReplayInstanceIds? instanceIds;

    internal static bool IsReplay => seeded is not null;
    internal static byte[] RollSeed() => IsReplay ? GetBytes(32) : [];

    internal static bool Initialize(string environment, string? seed, Database database)
    {
        var random = CreateSeededRandom(environment, seed);
        if (random is null)
        {
            // 同一进程从回放切回普通服务时，随机流和实例编号都应恢复默认来源。
            seeded = null;
            instanceIds = null;
            return false;
        }
        using var connection = database.Open();
        instanceIds = new ReplayInstanceIds(connection);
        seeded = random;
        return true;
    }

    public static string NewInstanceId() => instanceIds?.Next() ?? Guid.NewGuid().ToString("N");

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

internal sealed class ReplayInstanceIds
{
    private readonly long generation;
    private long nextId;

    public ReplayInstanceIds(SqliteConnection connection)
    {
        // 每次启动独占高位，旧版存档的高位为零。低位按创建顺序递增，不消耗游戏随机数。
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS replay_generation (id INTEGER PRIMARY KEY, generation INTEGER NOT NULL);
            INSERT INTO replay_generation VALUES (1, 1)
            ON CONFLICT(id) DO UPDATE SET generation = generation + 1
            RETURNING generation;
            """;
        generation = (long)command.ExecuteScalar()!;
    }

    public string Next() => $"{generation:x16}{Interlocked.Increment(ref nextId):x16}";
}

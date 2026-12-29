using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Tactable.Server.Table;

internal static class RoomRandom
{
    // 房间密钥不跟着撤销。只有工作桌面上的各序列位置随快照进退。
    internal static int Next(this RoomState room, BoardState board, string stream, int count)
    {
        if (ReplayRandom.IsReplay)
            return ReplayRandom.GetInt32(count);

        var position = board.RandomPositions.GetValueOrDefault(stream);
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8);
        writer.Write((byte)1);
        writer.Write(stream);
        writer.Write(position);
        var offset = data.Position;
        var range = 1L << 32;
        var limit = range - range % count;
        for (var attempt = 0; ; attempt++)
        {
            data.Position = offset;
            writer.Write(attempt);
            var hash = HMACSHA256.HashData(room.RandomKey, data.GetBuffer().AsSpan(0, (int)data.Length));
            var value = BinaryPrimitives.ReadUInt32LittleEndian(hash);
            if (value >= limit)
                continue;
            board.RandomPositions[stream] = position + 1;
            return (int)(value % count);
        }
    }

    internal static void Shuffle<T>(this RoomState room, BoardState board, string zoneId, T[] cards)
    {
        if (ReplayRandom.IsReplay)
        {
            ReplayRandom.Shuffle(cards);
            return;
        }
        for (var i = cards.Length - 1; i > 0; i--)
        {
            var j = room.Next(board, "deck:" + zoneId, i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
    }
}

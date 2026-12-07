using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Campaigns;

namespace Tactable.Server.Table;

internal sealed class RoomStore(Database database)
{
    public List<RoomState> LoadActive()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT snapshot FROM rooms WHERE archived = 0";
        using var reader = command.ExecuteReader();
        var rooms = new List<RoomState>();
        while (reader.Read())
        {
            rooms.Add(ModePreset.EnsureTrackers(JsonSerializer.Deserialize<RoomState>(reader.GetString(0), Database.Json)!));
        }

        return rooms;
    }

    public bool Insert(RoomState state)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rooms (id, code, snapshot) VALUES ($id, $code, $snapshot)
            ON CONFLICT (code) DO NOTHING
            """;
        command.Parameters.AddWithValue("$code", state.Code);
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(state, Database.Json));
        if (command.ExecuteNonQuery() == 0)
            return false;

        // 房间和活跃任务关联一起提交，防止两个请求同时开启任务。
        if (state.CampaignId is not null)
            CampaignStore.Attach(transaction, state);
        transaction.Commit();
        return true;
    }

    public void Save(RoomState state, string? operation = null, long? undoneSeq = null,
        CampaignSettlement? settlement = null)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE rooms SET snapshot = $snapshot WHERE id = $id";
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(state, Database.Json));
        command.ExecuteNonQuery();

        if (operation is not null)
        {
            var entry = state.Log[^1];
            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO room_operations (room_id, seq, at, seat, type, text, undone_seq)
                VALUES ($id, $seq, $at, $seat, $type, $text, $undone)
                """;
            command.Parameters.AddWithValue("$id", state.RoomId);
            command.Parameters.AddWithValue("$seq", entry.Seq);
            command.Parameters.AddWithValue("$at", entry.At);
            command.Parameters.AddWithValue("$seat", entry.Seat!);
            command.Parameters.AddWithValue("$type", operation);
            command.Parameters.AddWithValue("$text", entry.Text);
            command.Parameters.AddWithValue("$undone", (object?)undoneSeq ?? DBNull.Value);
            command.ExecuteNonQuery();
        }

        if (settlement is not null)
            CampaignStore.Complete(transaction, state, settlement);
        transaction.Commit();
    }

    public void Archive(RoomState room)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = "UPDATE rooms SET archived = 1 WHERE id = $id";
        command.Parameters.AddWithValue("$id", room.RoomId);
        command.ExecuteNonQuery();
        if (room.CampaignTaskStatus == RoomState.ActiveTask)
            CampaignStore.Complete(transaction, room, null);
        transaction.Commit();
    }
}

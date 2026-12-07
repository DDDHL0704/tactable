using System.Text.Json;
using Tactable.Server.Storage;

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
        command.CommandText = """
            INSERT INTO rooms (id, code, snapshot) VALUES ($id, $code, $snapshot)
            ON CONFLICT (code) DO NOTHING
            """;
        command.Parameters.AddWithValue("$code", state.Code);
        command.Parameters.AddWithValue("$id", state.RoomId);
        command.Parameters.AddWithValue("$snapshot", JsonSerializer.Serialize(state, Database.Json));
        return command.ExecuteNonQuery() == 1;
    }

    public void Save(RoomState state, string? operation = null, long? undoneSeq = null)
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

        transaction.Commit();
    }

    public void Archive(string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE rooms SET archived = 1 WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }
}

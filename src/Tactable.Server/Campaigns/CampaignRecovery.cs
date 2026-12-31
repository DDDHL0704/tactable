using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tactable.Server.Campaigns;

internal sealed record RecoveryCode(string Seat, string Code);
internal sealed record RecoverSeat(string? Code, string? CampaignId = null);
internal sealed record RecoveredSeat(string CampaignId, string Seat, string? ActiveRoomId);

internal sealed partial class CampaignStore
{
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public void BackfillRecoveryCodes()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT c.id, p.key FROM campaigns c, json_each(c.document, '$.story.players') p
            LEFT JOIN campaign_recovery r ON r.campaign_id = c.id AND r.seat = p.key
            WHERE r.seat IS NULL
            """;
        var missing = new List<(string CampaignId, string Seat)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
                missing.Add((reader.GetString(0), reader.GetString(1)));
        foreach (var (id, seat) in missing)
            IssueCode(transaction, id, seat);
        transaction.Commit();
    }

    private static string IssueCode(SqliteTransaction transaction, string id, string seat, string? previous = null)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = previous is null
            ? "INSERT INTO campaign_recovery (campaign_id, seat, code) VALUES ($id, $seat, $code) ON CONFLICT(code) DO NOTHING"
            : "UPDATE OR IGNORE campaign_recovery SET code = $code WHERE campaign_id = $id AND seat = $seat";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$seat", seat);
        var candidate = command.Parameters.Add("$code", SqliteType.Text);
        // 大厅只输入码就能恢复，必须在所有战役中唯一。
        while (true)
        {
            var code = RandomNumberGenerator.GetString(Alphabet, 8);
            candidate.Value = code;
            if (code != previous && command.ExecuteNonQuery() == 1)
                return code;
        }
    }

    public RecoveryCode? OwnCode(string id, Guid player, bool rotate)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: !rotate);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT r.seat, r.code FROM campaign_recovery r JOIN campaigns c ON c.id = r.campaign_id
            WHERE c.id = $id AND json_extract(c.document, '$.story.players.' || r.seat) = $player
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$player", player.ToString());
        string seat, code;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
                return null;
            seat = reader.GetString(0);
            code = reader.GetString(1);
        }
        if (rotate)
            code = IssueCode(transaction, id, seat, code);
        transaction.Commit();
        return new(seat, code.Insert(4, "-"));
    }

    public (RecoveredSeat Seat, Guid Previous)? Recover(RecoverSeat request, Guid player)
    {
        var code = request.Code?.Replace("-", "").Replace(" ", "").ToUpperInvariant();
        if (code is not { Length: 8 } || !code.All(Alphabet.Contains))
            return null;

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT campaign_id, seat FROM campaign_recovery WHERE code = $code";
        command.Parameters.AddWithValue("$code", code);
        string id, seat;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
                return null;
            id = reader.GetString(0);
            seat = reader.GetString(1);
        }
        if (request.CampaignId is not null && request.CampaignId != id)
            return null;
        var campaign = Read(connection, id, transaction);
        if (campaign?.Story is not { } story || !story.Players.TryGetValue(seat, out var previous))
            return null;
        var result = new RecoveredSeat(id, seat, campaign.ActiveRoomId);
        if (previous == player)
            return (result, previous);
        if (story.SeatOf(player) is not null)
            return null;

        // 只改三处绑定，不走普通保存。回执、撤销历史和存档版本都留在原处。
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$seat", seat);
        command.Parameters.AddWithValue("$player", player.ToString());
        command.CommandText = """
            UPDATE campaigns SET document = json_set(document, '$.story.players.' || $seat, $player)
            WHERE id = $id
            """;
        command.ExecuteNonQuery();
        command.CommandText = """
            UPDATE campaign_index SET document = json_set(document, '$.players.' || $seat, $player)
            WHERE id = $id AND updated_at = (SELECT updated_at FROM campaigns WHERE id = $id)
            """;
        if (command.ExecuteNonQuery() == 0)
        {
            story.Players[seat] = player;
            SaveIndex(connection, campaign, transaction);
        }

        // 按存档给出的房号查，含已归档的任务。老活动房可能只在内存中补过席主。
        var roomIds = campaign.Tasks.Select(task => task.RoomId).ToHashSet();
        if (campaign.ActiveRoomId is { } active)
            roomIds.Add(active);
        command.Parameters.AddWithValue("$rooms", JsonSerializer.Serialize(roomIds));
        command.Parameters.AddWithValue("$active", (object?)campaign.ActiveRoomId ?? DBNull.Value);
        command.Parameters.AddWithValue("$old", previous.ToString());
        command.CommandText = """
            SELECT count(*) FROM rooms
            WHERE id IN (SELECT value FROM json_each($rooms))
              AND json_extract(snapshot, '$.campaignId') = $id
              AND (json_extract(snapshot, '$.seats.' || $seat || '.playerId') IS NULL
                   OR json_extract(snapshot, '$.seats.' || $seat || '.playerId') = $old)
            """;
        if ((long)command.ExecuteScalar()! != roomIds.Count)
            return null;
        command.CommandText = """
            UPDATE rooms SET snapshot = json_set(snapshot, '$.seats.' || $seat || '.playerId', $player)
            WHERE id IN (SELECT value FROM json_each($rooms))
              AND (id = $active OR json_extract(snapshot, '$.seats.' || $seat || '.playerId') = $old)
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return (result, previous);
    }
}

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table;

namespace Tactable.Server.Campaigns;

internal sealed class CampaignStore(Database database, PackageStore packages)
{
    public List<CampaignSummary> List()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document FROM campaigns ORDER BY updated_at DESC, id";
        using var reader = command.ExecuteReader();
        var result = new List<CampaignSummary>();
        while (reader.Read())
        {
            var campaign = JsonSerializer.Deserialize<Campaign>(reader.GetString(0), Database.Json)!;
            result.Add(new(campaign.Id, campaign.Name, campaign.PackageId, campaign.ActiveRoomId, campaign.UpdatedAt));
        }

        return result;
    }

    public Campaign? Get(string id)
    {
        using var connection = database.Open();
        return Read(connection, id);
    }

    public Campaign Create(CreateCampaign request)
    {
        Validate(request.Name, request.Sides);
        if (string.IsNullOrEmpty(request.PackageId) || packages.Get(request.PackageId) is null)
            throw new CampaignException(StatusCodes.Status400BadRequest, "找不到内容包");

        var campaign = new Campaign(RoomState.NewId(), request.Name.Trim(), request.PackageId, null, DateTimeOffset.UtcNow,
            request.Sides, []);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO campaigns (id, updated_at, document) VALUES ($id, $updatedAt, $document)";
        BindCampaign(command, campaign);
        command.ExecuteNonQuery();
        return campaign;
    }

    public Campaign Update(string id, UpdateCampaign request)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var campaign = RequireIdle(transaction, id);
        Validate(request.Name, request.Sides);
        campaign = campaign with { Name = request.Name.Trim(), Sides = request.Sides, UpdatedAt = DateTimeOffset.UtcNow };
        Save(transaction, campaign);
        transaction.Commit();
        return campaign;
    }

    public void Delete(string id)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        RequireIdle(transaction, id);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM campaigns WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public static void Attach(SqliteTransaction transaction, RoomState room)
    {
        var campaign = RequireIdle(transaction, room.CampaignId!);
        if (campaign.PackageId != room.Package.Id)
            throw new CampaignException(StatusCodes.Status400BadRequest, "内容包与战役存档不一致");

        Save(transaction, campaign with { ActiveRoomId = room.RoomId, UpdatedAt = room.UpdatedAt });
    }

    public static void Complete(SqliteTransaction transaction, RoomState room, CampaignSettlement? settlement)
    {
        var campaign = Read(transaction.Connection!, room.CampaignId!, transaction);
        if (campaign?.ActiveRoomId != room.RoomId)
            throw new CampaignException(StatusCodes.Status409Conflict, "战役存档的活跃房间已变更");

        var after = settlement?.Sides ?? campaign.Sides;
        var task = new CampaignTask(room.RoomId, room.ScenarioId, settlement is null ? "abandoned" : "settled",
            room.UpdatedAt, settlement?.Notes, campaign.Sides, after);
        Save(transaction, campaign with
        {
            ActiveRoomId = null,
            UpdatedAt = task.EndedAt,
            Sides = after,
            Tasks = [.. campaign.Tasks, task]
        });
    }

    private static Campaign RequireIdle(SqliteTransaction transaction, string id)
    {
        var campaign = Read(transaction.Connection!, id, transaction)
            ?? throw new CampaignException(StatusCodes.Status404NotFound, "找不到战役存档");
        if (campaign.ActiveRoomId is not null)
            throw new CampaignException(StatusCodes.Status409Conflict, "战役已有进行中的任务房间");
        return campaign;
    }

    private static Campaign? Read(SqliteConnection connection, string id, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT document FROM campaigns WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string document
            ? JsonSerializer.Deserialize<Campaign>(document, Database.Json) : null;
    }

    private static void Save(SqliteTransaction transaction, Campaign campaign)
    {
        using var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE campaigns SET updated_at = $updatedAt, document = $document WHERE id = $id";
        BindCampaign(command, campaign);
        command.ExecuteNonQuery();
    }

    private static void BindCampaign(SqliteCommand command, Campaign campaign)
    {
        command.Parameters.AddWithValue("$id", campaign.Id);
        command.Parameters.AddWithValue("$updatedAt", campaign.UpdatedAt);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(campaign, Database.Json));
    }

    private static void Validate(string? name, CampaignSides? sides)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new CampaignException(StatusCodes.Status400BadRequest, "请填写战役名称");
        if (!CampaignValidation.ValidSides(sides))
            throw new CampaignException(StatusCodes.Status400BadRequest, "请填写双方有效的数值和物品");
    }
}

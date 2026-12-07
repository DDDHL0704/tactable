using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tactable.Server.Storage;

namespace Tactable.Server.Plans;

internal sealed class PlanStore(Database database)
{
    public List<Plan> List(Guid player, string packageId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT document FROM plans WHERE player_id = $player AND package_id = $package ORDER BY id
            """;
        command.Parameters.AddWithValue("$player", player.ToString());
        command.Parameters.AddWithValue("$package", packageId);
        using var reader = command.ExecuteReader();
        var plans = new List<Plan>();
        while (reader.Read())
        {
            plans.Add(JsonSerializer.Deserialize<Plan>(reader.GetString(0), Database.Json)!);
        }

        return plans;
    }

    public Plan? Get(Guid player, Guid id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document FROM plans WHERE id = $id AND player_id = $player";
        BindIdentity(command, player, id);
        return command.ExecuteScalar() is string document
            ? JsonSerializer.Deserialize<Plan>(document, Database.Json) : null;
    }

    public Plan? Save(Guid player, Guid id, SavePlan request)
    {
        var plan = new Plan(id.ToString(), request.Name.Trim(), request.PackageId, request.Groups, request.Cards);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO plans (id, player_id, package_id, document) VALUES ($id, $player, $package, $document)
            ON CONFLICT (id) DO UPDATE SET package_id = excluded.package_id, document = excluded.document
                WHERE plans.player_id = excluded.player_id
            """;
        BindIdentity(command, player, id);
        command.Parameters.AddWithValue("$package", plan.PackageId);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(plan, Database.Json));
        return command.ExecuteNonQuery() == 1 ? plan : null;
    }

    public bool Delete(Guid player, Guid id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM plans WHERE id = $id AND player_id = $player";
        BindIdentity(command, player, id);
        return command.ExecuteNonQuery() == 1;
    }

    private static void BindIdentity(SqliteCommand command, Guid player, Guid id)
    {
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$player", player.ToString());
    }
}

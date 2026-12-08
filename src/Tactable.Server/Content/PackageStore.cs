using System.Text.Json;
using System.Text.Json.Serialization;
using Tactable.Server.Storage;

namespace Tactable.Server.Content;

internal sealed record PackageSummary(
    string Id, string Name, int Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NameZh);

internal sealed class PackageStore(Database database)
{
    public IReadOnlyList<PackageSummary> List()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, version, json_extract(document, '$.nameZh') FROM packages ORDER BY id";
        using var reader = command.ExecuteReader();
        var packages = new List<PackageSummary>();
        while (reader.Read())
        {
            var nameZh = reader.IsDBNull(3) ? null : reader.GetString(3);
            packages.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                string.IsNullOrWhiteSpace(nameZh) ? null : nameZh));
        }

        return packages;
    }

    public PackageDef? Get(string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document FROM packages WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<PackageDef>(json, Database.Json)
            : null;
    }

    public void Save(PackageDef package, bool seed = false)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO packages (id, name, version, document) VALUES ($id, $name, $version, $document)
            ON CONFLICT (id)
            """ + (seed ? " DO NOTHING" : """
             DO UPDATE SET name = excluded.name, version = excluded.version, document = excluded.document
            """);
        command.Parameters.AddWithValue("$id", package.Id);
        command.Parameters.AddWithValue("$name", package.Name);
        command.Parameters.AddWithValue("$version", package.Version);
        command.Parameters.AddWithValue("$document", JsonSerializer.Serialize(package, Database.Json));
        command.ExecuteNonQuery();
    }
}

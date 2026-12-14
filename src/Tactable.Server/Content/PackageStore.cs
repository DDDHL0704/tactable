using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Content;

internal sealed class PackageVersionConflictException : Exception
{
    public PackageVersionConflictException()
        : base("内容包已更新，请先刷新后再保存") { }
}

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
        return Get(connection, id);
    }

    private static PackageDef? Get(SqliteConnection connection, string id, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT document FROM packages WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is string json
            ? JsonSerializer.Deserialize<PackageDef>(json, Database.Json)
            : null;
    }

    public void SavePublicEdit(PackageDef package)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var previous = Get(connection, package.Id, transaction);
        if (previous is not null && package.Version != previous.Version + 1)
            throw new PackageVersionConflictException();
        // 编辑器保存的是公开版本。剧本场景的布置和正文由 ZIP 更新。
        PackageValidation.Require(package.Scenarios is not null, "内容包缺少场景列表");
        var scripts = (previous?.Scenarios ?? []).Where(scenario => scenario.Script is not null).ToDictionary(scenario => scenario.Id);
        PackageValidation.Require(scripts.Keys.All(id => package.Scenarios!.Any(scenario => scenario?.Id == id)),
            "含剧本的场景只能通过 ZIP 移除");
        var editedBooks = (package.Storybooks ?? []).ToLookup(book => book?.Id);
        package = package with
        {
            Storybooks = (previous?.Storybooks ?? []).Select(book =>
                editedBooks[book.Id].FirstOrDefault() is { } edit ? book with
                {
                    Source = edit.Source,
                    Preparation = UpdateDeckNames(book.Preparation, edit.Preparation)
                } : book).ToArray(),
            Scenarios = package.Scenarios!.Select(scenario => scenario is not null && scripts.TryGetValue(scenario.Id ?? "", out var saved)
                ? scenario with { Script = saved.Script, Tokens = saved.Tokens, HasScript = null }
                : scenario is null ? null! : scenario with { Script = null, HasScript = null }).ToArray()
        };
        PackageValidation.Validate(package);
        Save(connection, package, seed: false, transaction);
        transaction.Commit();
    }

    private static StoryPreparation? UpdateDeckNames(StoryPreparation? preparation, StoryPreparation? edit)
    {
        if (preparation is null || edit?.Decks is not { } decks)
            return preparation;

        var editedDecks = decks.ToLookup(deck => deck?.Id);
        return preparation with
        {
            Decks = preparation.Decks.Select(deck => editedDecks[deck.Id].FirstOrDefault() is { } edited
                ? deck with { Name = edited.Name, NameZh = edited.NameZh }
                : deck).ToArray()
        };
    }

    public void Save(PackageDef package, bool seed = false)
    {
        using var connection = database.Open();
        Save(connection, package, seed);
    }

    private static void Save(SqliteConnection connection, PackageDef package, bool seed, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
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

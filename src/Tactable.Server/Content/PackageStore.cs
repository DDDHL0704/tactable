using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Content;

internal sealed class PackageRevisionConflictException : Exception
{
    public PackageRevisionConflictException()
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

    // 每项素材单独上传，只查包编号，避免反复读取并反序列化整份内容。
    public bool Exists(string id)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM packages WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is not null;
    }

    public PackageDef? Get(string id)
    {
        using var connection = database.Open();
        return ReadDocument(connection, id) is { } document
            ? JsonSerializer.Deserialize<PackageDef>(document, Database.Json)
            : null;
    }

    public (PackageDef Package, string Revision)? GetWithRevision(string id)
    {
        using var connection = database.Open();
        var document = ReadDocument(connection, id);
        if (document is null || JsonSerializer.Deserialize<PackageDef>(document, Database.Json) is not { } package)
            return null;
        return (package, Revision(document));
    }

    private static string? ReadDocument(SqliteConnection connection, string id, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT document FROM packages WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string;
    }

    private static string Revision(string document) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(document)));

    public string SavePublicEdit(PackageDef package, string? expectedRevision)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var document = ReadDocument(connection, package.Id, transaction);
        // ZIP 可以在版本号相同时更新内容，因此以事务内读到的文档为准。
        if (expectedRevision is not null && (document is null || Revision(document) != expectedRevision))
            throw new PackageRevisionConflictException();
        var previous = document is null ? null : JsonSerializer.Deserialize<PackageDef>(document, Database.Json);
        // 编辑器保存的是公开版本。剧本场景的布置和正文由 ZIP 更新。
        PackageValidation.Require(package.Scenarios is not null, "内容包缺少场景列表");
        var scripts = (previous?.Scenarios ?? []).Where(scenario => scenario.Script is not null).ToDictionary(scenario => scenario.Id);
        PackageValidation.Require(scripts.Keys.All(id => package.Scenarios!.Any(scenario => scenario?.Id == id)),
            "含剧本的场景只能通过 ZIP 移除");
        // 用本事务的原包重建公开地图。只恢复完全没改过的投影，避免覆盖真实地图编辑。
        if (previous is not null && package.Maps is not null
            && previous.Scenarios.Any(scene => scene.Script?.Regions?.Any(region => region.Hidden) == true))
        {
            var shown = StoryMapReveal.PublicMaps(previous).ToDictionary(map => map.Id);
            var originals = previous.Maps.ToDictionary(map => map.Id);
            package = package with
            {
                Maps = package.Maps.Select(map => map?.Id is { } id && shown.TryGetValue(id, out var visible)
                    && !ReferenceEquals(visible, originals[id])
                    && JsonElement.DeepEquals(JsonSerializer.SerializeToElement(visible, Database.Json),
                        JsonSerializer.SerializeToElement(map, Database.Json)) ? originals[id] : map!).ToArray()
            };
        }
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
                : scenario is null ? null! : scenario with
                {
                    Script = null, HasScript = null,
                    Tokens = RestoreDarkTokens(scenario, previous?.Scenarios.FirstOrDefault(item => item.Id == scenario.Id))
                }).ToArray()
        };
        PackageValidation.Validate(package);
        var saved = Save(connection, package, seed: false, transaction);
        transaction.Commit();
        return Revision(saved);
    }

    // 公开版本不给暗面标记的定义。编辑器只能删它们，不能挪，按格子找回原来的标记。
    private static ScenarioToken[] RestoreDarkTokens(ScenarioDef scenario, ScenarioDef? saved)
    {
        if (scenario.Tokens?.Any(token => token is { FaceUp: false, DefId: null }) != true)
            return scenario.Tokens!;
        var dark = (saved?.Tokens ?? []).Where(token => token.FaceUp == false).ToList();
        return scenario.Tokens.Select(token =>
        {
            if (token is not { FaceUp: false, DefId: null })
                return token;
            var index = dark.FindIndex(item => item.X == token.X && item.Y == token.Y);
            PackageValidation.Require(index >= 0, $"场景 {scenario.Id} 的暗面标记只能通过 ZIP 移动");
            var original = dark[index];
            dark.RemoveAt(index);
            return original;
        }).ToArray();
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

    private static string Save(SqliteConnection connection, PackageDef package, bool seed, SqliteTransaction? transaction = null)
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
        var document = JsonSerializer.Serialize(package, Database.Json);
        command.Parameters.AddWithValue("$document", document);
        command.ExecuteNonQuery();
        return document;
    }
}

using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tactable.Server.Storage;

internal sealed class Database
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string connectionString;

    public Database(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var root = new DirectoryInfo(environment.ContentRootPath);
        var directory = root;
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tactable.slnx")))
        {
            directory = directory.Parent;
        }

        DataPath = configuration["Tactable:DataPath"] ?? Path.Combine((directory ?? root).FullName, "data");
        Directory.CreateDirectory(DataPath);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(DataPath, "tactable.db"),
            ForeignKeys = true
        }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        using var schema = typeof(Database).Assembly
            .GetManifestResourceStream("Tactable.Server.Storage.schema.sql")!;
        using var reader = new StreamReader(schema);
        command.CommandText = reader.ReadToEnd();
        command.ExecuteNonQuery();

        // SQLite 的 ADD COLUMN 不能单独重跑。持有写事务检查列后再加，重复启动安全。
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM pragma_table_info('room_operations') WHERE name = 'undone_to_seq'";
        if (command.ExecuteScalar() is null)
        {
            command.CommandText = "ALTER TABLE room_operations ADD COLUMN undone_to_seq INTEGER";
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public string DataPath { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }
}

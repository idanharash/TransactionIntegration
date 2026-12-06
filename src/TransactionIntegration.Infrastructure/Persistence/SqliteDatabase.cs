using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace TransactionIntegration.Infrastructure.Persistence;

public sealed class SqliteDatabase(IOptions<DatabaseOptions> options)
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = Path.GetFullPath(options.Value.FilePath),
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
        DefaultTimeout = options.Value.BusyTimeoutSeconds,
    }.ToString();

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    /// <summary>Applies the embedded schema.sql. Safe to run on every start.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var stream = typeof(SqliteDatabase).Assembly.GetManifestResourceStream("TransactionIntegration.Infrastructure.schema.sql")
            ?? throw new InvalidOperationException("Embedded schema.sql not found.");
        using var reader = new StreamReader(stream);
        var schema = await reader.ReadToEndAsync(cancellationToken);

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = schema;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

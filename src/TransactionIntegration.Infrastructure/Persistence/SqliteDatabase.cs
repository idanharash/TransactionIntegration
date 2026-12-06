using Microsoft.Data.Sqlite;

namespace TransactionIntegration.Infrastructure.Persistence;

/// <param name="busyTimeoutSeconds">How long SQLite itself waits for a lock before reporting the database as busy.</param>
public sealed class SqliteDatabase(string databasePath, int busyTimeoutSeconds = 30)
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = false,
        DefaultTimeout = busyTimeoutSeconds,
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

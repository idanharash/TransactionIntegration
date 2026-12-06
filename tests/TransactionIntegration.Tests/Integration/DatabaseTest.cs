using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure.Persistence;
using TransactionIntegration.Infrastructure.Sources;

namespace TransactionIntegration.Tests.Integration;

/// <summary>Base class: a real SQLite database file per test, deleted afterwards.</summary>
public abstract class DatabaseTest : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ti-test-{Guid.NewGuid():N}.db");

    public SqliteDatabase Database { get; }
    public SqliteTransactionStore Store { get; }

    protected DatabaseTest()
    {
        Database = new SqliteDatabase(_path);
        Store = new SqliteTransactionStore(Database, TimeProvider.System);
    }

    public static string SampleFile(string name) => Path.Combine(AppContext.BaseDirectory, "data", name);

    public IngestionService Ingestion(int batchSize = 1000) =>
        new(Store, new IngestionOptions { BatchSize = batchSize }, NullLogger<IngestionService>.Instance);

    public CoreBankingCsvSource CoreBankingSource(string? path = null) =>
        new(path ?? SampleFile("core_banking.csv"), new CoreBankingNormalizer(TestReferenceData.Create()));

    public CardProcessorJsonSource CardProcessorSource(string? path = null) =>
        new(path ?? SampleFile("card_processor.json"), new CardProcessorNormalizer(TestReferenceData.Create()));

    public async Task<List<T>> QueryAsync<T>(string sql, object? param = null)
    {
        await using var connection = await Database.OpenAsync(CancellationToken.None);
        return (await connection.QueryAsync<T>(sql, param)).ToList();
    }

    public async Task<T> ScalarAsync<T>(string sql, object? param = null)
    {
        await using var connection = await Database.OpenAsync(CancellationToken.None);
        return await connection.ExecuteScalarAsync<T>(sql, param) ?? throw new InvalidOperationException("No value.");
    }

    public Task InitializeAsync() => Database.InitializeAsync(CancellationToken.None);

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        return Task.CompletedTask;
    }
}

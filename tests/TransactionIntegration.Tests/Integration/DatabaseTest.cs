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
    protected readonly string DatabasePath = Path.Combine(Path.GetTempPath(), $"ti-test-{Guid.NewGuid():N}.db");

    public SqliteDatabase Database { get; }
    public SqliteTransactionStore Store { get; }

    protected DatabaseTest()
    {
        Database = new SqliteDatabase(DatabasePath);
        Store = CreateStore(Database, new RetryOptions());
    }

    public static SqliteTransactionStore CreateStore(SqliteDatabase database, RetryOptions retry) =>
        new(database, TimeProvider.System, retry, NullLogger<SqliteTransactionStore>.Instance);

    public static string SampleFile(string name) => Path.Combine(AppContext.BaseDirectory, "data", name);

    public IngestionService Ingestion(int batchSize = 1000, ITransactionStore? store = null) =>
        new(store ?? Store, new IngestionOptions { BatchSize = batchSize }, NullLogger<IngestionService>.Instance);

    public CoreBankingCsvSource CoreBankingSource(string? path = null) =>
        new(path ?? SampleFile("core_banking.csv"), new CoreBankingLineParser(), new CoreBankingNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

    public CardProcessorJsonSource CardProcessorSource(string? path = null) =>
        new(path ?? SampleFile("card_processor.json"), new CardTransactionJsonParser(), new CardProcessorNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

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
        File.Delete(DatabasePath);
        return Task.CompletedTask;
    }
}

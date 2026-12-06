using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
        Database = new SqliteDatabase(Options.Create(new DatabaseOptions { FilePath = DatabasePath }));
        Store = CreateStore(Database, new RetryOptions());
    }

    public static SqliteTransactionStore CreateStore(SqliteDatabase database, RetryOptions retry) =>
        new(database, TimeProvider.System, Options.Create(retry), NullLogger<SqliteTransactionStore>.Instance);

    public static string SampleFile(string name) => Path.Combine(AppContext.BaseDirectory, "data", name);

    public IngestionService Ingestion(int batchSize = 1000, ITransactionStore? store = null) =>
        new(store ?? Store, Options.Create(new IngestionOptions { BatchSize = batchSize }), NullLogger<IngestionService>.Instance);

    public CoreBankingAdapter CoreBankingSource(string? path = null) =>
        new(Options.Create(new CoreBankingOptions { FilePath = path ?? SampleFile("core_banking.csv") }), new CoreBankingNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

    public CardProcessorAdapter CardProcessorSource(string? path = null) =>
        new(Options.Create(new CardProcessorOptions { FilePath = path ?? SampleFile("card_processor.json") }), new CardProcessorNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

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

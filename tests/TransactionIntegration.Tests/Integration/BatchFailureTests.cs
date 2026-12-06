using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure.Sources;
using TransactionIntegration.Infrastructure.Persistence;

namespace TransactionIntegration.Tests.Integration;

public class BatchFailureTests : DatabaseTest
{
    private readonly CoreBankingAdapter _adapter = new(Options.Create(new CoreBankingOptions()), new CoreBankingNormalizer(new TransactionRules(TestReferenceData.Create()), TestReferenceData.Create()));

    private RecordResult Valid(string transactionRef) =>
        _adapter.Read($"{transactionRef};0012345;LEVI DANA;TLV;01/10/2026;-10.00;ILS;20;SHOP");

    /// <summary>Bypasses normalization: lowercase currency violates the table's CHECK constraint (a non-transient failure).</summary>
    private RecordResult Invalid(string transactionRef) =>
        Valid(transactionRef) is { Transaction: { } t } r ? r with { Transaction = t with { Currency = "ils" } } : throw new InvalidOperationException();

    private RecordResult Rejected(string transactionRef) =>
        _adapter.Read($"{transactionRef};0012345;;TLV;01/10/2026;-10.00;ILS;20;SHOP");

    private async Task<(long Transactions, long Issues)> CountsAsync() =>
        (await ScalarAsync<long>("SELECT COUNT(*) FROM Transactions"), await ScalarAsync<long>("SELECT COUNT(*) FROM DataQualityIssues"));

    [Fact]
    public async Task Failed_batch_is_rolled_back_completely()
    {
        var exception = await Assert.ThrowsAsync<SqliteException>(() =>
            Store.SaveBatchAsync([Valid("A-1"), Rejected("A-2"), Invalid("A-3")], CancellationToken.None));

        Assert.Equal(19, exception.SqliteErrorCode); // constraint violation: not retried
        Assert.Equal((0L, 0L), await CountsAsync());
    }

    [Fact]
    public async Task Run_stops_at_the_failed_batch_and_keeps_earlier_batches()
    {
        var source = new ListSource([Valid("A-1"), Rejected("A-2"), Invalid("A-3"), Valid("A-4")]);

        await Assert.ThrowsAsync<SqliteException>(() => Ingestion(batchSize: 2).IngestAsync(source, CancellationToken.None));

        Assert.Equal((1L, 1L), await CountsAsync()); // first batch only: A-1 and the rejection of A-2
        Assert.Equal("A-1", await ScalarAsync<string>("SELECT TransactionRef FROM Transactions"));
    }

    [Fact]
    public async Task Transient_lock_is_retried_and_the_batch_succeeds()
    {
        await using var locker = await LockDatabaseAsync();
        var logger = new WarningLogger(onWarning: () => locker.Rollback()); // release the lock after the first failed attempt
        var store = new SqliteTransactionStore(new SqliteDatabase(Options.Create(new DatabaseOptions { FilePath = DatabasePath, BusyTimeoutSeconds = 1 })), TimeProvider.System,
            Options.Create(new RetryOptions { MaxAttempts = 3, Delay = TimeSpan.FromMilliseconds(10) }), logger);

        var result = await store.SaveBatchAsync([Valid("A-1")], CancellationToken.None);

        Assert.Equal((1, 1), (result.Inserted, logger.Warnings));
        Assert.Equal((1L, 0L), await CountsAsync());
    }

    [Fact]
    public async Task Persistent_lock_stops_after_the_bounded_number_of_attempts()
    {
        await using var locker = await LockDatabaseAsync();
        var logger = new WarningLogger(onWarning: () => { });
        var store = new SqliteTransactionStore(new SqliteDatabase(Options.Create(new DatabaseOptions { FilePath = DatabasePath, BusyTimeoutSeconds = 1 })), TimeProvider.System,
            Options.Create(new RetryOptions { MaxAttempts = 3, Delay = TimeSpan.FromMilliseconds(10) }), logger);

        var exception = await Assert.ThrowsAsync<SqliteException>(() => store.SaveBatchAsync([Valid("A-1")], CancellationToken.None));

        Assert.Equal((5, 2), (exception.SqliteErrorCode, logger.Warnings)); // SQLITE_BUSY; 3 attempts = 2 retries
        locker.Rollback();
        Assert.Equal((0L, 0L), await CountsAsync());
    }

    private async Task<DatabaseLock> LockDatabaseAsync()
    {
        var connection = await Database.OpenAsync(CancellationToken.None);
        return new DatabaseLock(connection, connection.BeginTransaction(deferred: false)); // immediate: takes the write lock
    }

    /// <summary>Another connection holding the write lock until <see cref="Rollback"/>.</summary>
    private sealed class DatabaseLock(SqliteConnection connection, SqliteTransaction transaction) : IAsyncDisposable
    {
        private bool _released;

        public void Rollback()
        {
            if (!_released)
            {
                transaction.Rollback();
                _released = true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Rollback();
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class ListSource(IReadOnlyList<RecordResult> records) : ITransactionSource
    {
        public string SourceSystem => SourceSystems.CoreBanking;

        public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var record in records)
            {
                await Task.Yield();
                yield return record;
            }
        }
    }

    private sealed class WarningLogger(Action onWarning) : ILogger<SqliteTransactionStore>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
                onWarning();
            }
        }
    }
}

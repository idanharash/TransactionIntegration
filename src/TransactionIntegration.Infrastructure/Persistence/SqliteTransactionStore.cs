using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure.Persistence;

/// <summary>
/// Saves a batch in one SQLite transaction. Same-source duplicates are detected by the affected-row count of
/// INSERT ... ON CONFLICT DO NOTHING; quality issues use the same pattern, so repeated ingestion adds nothing.
/// A transient failure (database busy or locked) retries the whole batch a bounded number of times; any other
/// failure, or the last attempt, is thrown so the run stops.
/// </summary>
public sealed class SqliteTransactionStore(
    SqliteDatabase database, TimeProvider timeProvider, RetryOptions retry, ILogger<SqliteTransactionStore> logger) : ITransactionStore
{
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    private const string InsertTransactionSql = """
        INSERT INTO Transactions (SourceSystem, TransactionRef, CustomerRef, CustomerFullName, TransactionTimestampUtc,
            OriginalOffset, BusinessDate, Direction, OriginalAmountMinor, Currency, IlsAmountMinor, Category, Description,
            RequiresReview, IngestedAtUtc)
        VALUES (@SourceSystem, @TransactionRef, @CustomerRef, @CustomerFullName, @TransactionTimestampUtc,
            @OriginalOffset, @BusinessDate, @Direction, @OriginalAmountMinor, @Currency, @IlsAmountMinor, @Category, @Description,
            @RequiresReview, @IngestedAtUtc)
        ON CONFLICT (SourceSystem, TransactionRef) DO NOTHING;
        """;

    private const string InsertIssueSql = """
        INSERT INTO DataQualityIssues (SourceSystem, TransactionRef, IssueType, Outcome, Reason, OriginalValue,
            CorrectedValue, RecordContent, DetectedAtUtc)
        VALUES (@SourceSystem, @TransactionRef, @IssueType, @Outcome, @Reason, @OriginalValue,
            @CorrectedValue, @RecordContent, @DetectedAtUtc)
        ON CONFLICT (SourceSystem, TransactionRef, IssueType) DO NOTHING;
        """;

    private const string FindPotentialDuplicatesSql = """
        SELECT SourceSystem || ' ' || TransactionRef
        FROM Transactions
        WHERE CustomerRef = @CustomerRef AND BusinessDate = @BusinessDate AND OriginalAmountMinor = @OriginalAmountMinor
          AND Currency = @Currency AND Direction = @Direction AND SourceSystem <> @SourceSystem
        ORDER BY SourceSystem, TransactionRef;
        """;

    public async Task<BatchResult> SaveBatchAsync(IReadOnlyList<RecordResult> batch, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SaveBatchOnceAsync(batch, cancellationToken);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode is SqliteBusy or SqliteLocked && attempt < retry.MaxAttempts)
            {
                logger.LogWarning("Transient database error (code {Code}) on attempt {Attempt} of {MaxAttempts}; retrying the batch",
                    exception.SqliteErrorCode, attempt, retry.MaxAttempts);
                await Task.Delay(retry.Delay * attempt, timeProvider, cancellationToken);
            }
        }
    }

    private async Task<BatchResult> SaveBatchOnceAsync(IReadOnlyList<RecordResult> batch, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        int inserted = 0, duplicates = 0, rejected = 0, corrected = 0, potentialDuplicates = 0;

        foreach (var record in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.Transaction is not { } t)
            {
                await InsertIssuesAsync(connection, transaction, record, record.Issues, record.RawContent, now);
                rejected++;
                continue;
            }

            var row = TransactionRow.From(t, now);
            if (await connection.ExecuteAsync(InsertTransactionSql, row, transaction) == 0)
            {
                var duplicate = new QualityIssue(IssueTypes.Duplicate, IssueOutcome.Duplicate,
                    "Transaction reference already loaded from this source; not inserted again.");
                await InsertIssuesAsync(connection, transaction, record, [duplicate], record.RawContent, now);
                duplicates++;
                continue;
            }

            inserted++;
            if (record.Issues.Count > 0)
            {
                await InsertIssuesAsync(connection, transaction, record, record.Issues, null, now);
                corrected++;
            }

            var matches = (await connection.QueryAsync<string>(FindPotentialDuplicatesSql, row, transaction)).ToList();
            if (matches.Count > 0)
            {
                var issue = new QualityIssue(IssueTypes.PotentialDuplicate, IssueOutcome.PotentialDuplicate,
                    $"Same customer, business date, amount, currency and direction as {string.Join(", ", matches)}; both kept until reconciliation.",
                    OriginalValue: string.Join(", ", matches));
                await InsertIssuesAsync(connection, transaction, record, [issue], null, now);
                potentialDuplicates++;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new BatchResult(inserted, duplicates, rejected, corrected, potentialDuplicates);
    }

    private static Task InsertIssuesAsync(SqliteConnection connection, SqliteTransaction transaction, RecordResult record,
        IEnumerable<QualityIssue> issues, string? recordContent, string now) =>
        connection.ExecuteAsync(InsertIssueSql, issues.Select(issue => new
        {
            record.SourceSystem,
            record.TransactionRef,
            issue.IssueType,
            Outcome = OutcomeName(issue.Outcome),
            issue.Reason,
            issue.OriginalValue,
            issue.CorrectedValue,
            RecordContent = recordContent,
            DetectedAtUtc = now,
        }), transaction);

    private static string OutcomeName(IssueOutcome outcome) => outcome switch
    {
        IssueOutcome.Rejected => "REJECTED",
        IssueOutcome.Corrected => "CORRECTED",
        IssueOutcome.Duplicate => "DUPLICATE",
        IssueOutcome.PotentialDuplicate => "POTENTIAL_DUPLICATE",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private sealed record TransactionRow(
        string SourceSystem, string TransactionRef, string CustomerRef, string CustomerFullName, string TransactionTimestampUtc,
        string OriginalOffset, string BusinessDate, string Direction, long OriginalAmountMinor, string Currency, long IlsAmountMinor,
        string Category, string? Description, int RequiresReview, string IngestedAtUtc)
    {
        public static TransactionRow From(NormalizedTransaction t, string now) => new(
            t.SourceSystem,
            t.TransactionRef,
            t.CustomerRef,
            t.CustomerFullName,
            t.TransactionTimestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            FormatOffset(t.TransactionTimestamp.Offset),
            t.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            t.Direction == Core.Model.Direction.Debit ? "DEBIT" : "CREDIT",
            MinorUnits.From(t.OriginalAmount),
            t.Currency,
            MinorUnits.From(t.IlsAmount),
            t.Category,
            t.Description,
            t.RequiresReview ? 1 : 0,
            now);

        private static string FormatOffset(TimeSpan offset) =>
            (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }
}

public sealed class RetryOptions
{
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(200);
}

public static class MinorUnits
{
    /// <summary>Exact conversion of a 2-decimal amount to minor units; anything finer is a bug upstream.</summary>
    public static long From(decimal amount)
    {
        var minor = amount * 100m;
        if (minor != decimal.Truncate(minor))
        {
            throw new InvalidOperationException("Amount has more than two decimal places.");
        }

        return (long)minor;
    }
}

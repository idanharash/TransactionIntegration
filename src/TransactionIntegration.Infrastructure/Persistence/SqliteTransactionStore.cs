using System.Globalization;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure.Persistence;

/// <summary>
/// Saves a batch in one SQLite transaction with set-based statements:
/// multi-row INSERT ... ON CONFLICT DO NOTHING RETURNING for transactions (rows not returned are same-source duplicates),
/// one join for cross-source potential duplicates, and multi-row INSERT ... ON CONFLICT DO NOTHING for quality issues.
/// Statements are split into chunks of at most <see cref="MaxParametersPerStatement"/> parameters.
/// A transient failure (database busy or locked) retries the whole batch a bounded number of times; any other
/// failure, or the last attempt, is thrown so the run stops.
/// </summary>
public sealed class SqliteTransactionStore(
    SqliteDatabase database, TimeProvider timeProvider, RetryOptions retry, ILogger<SqliteTransactionStore> logger) : ITransactionStore
{
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    /// <summary>
    /// Parameters per multi-row statement. SQLite's hard limit is 32,766, but it resolves named parameters by a linear
    /// search, so binding a statement costs O(parameters²): around 2,000 keeps binding cheap while a 1,000-row batch
    /// still needs only about 10 statements instead of thousands.
    /// </summary>
    internal const int MaxParametersPerStatement = 2_000;

    private static readonly string[] TransactionColumns =
    [
        "SourceSystem", "TransactionRef", "CustomerRef", "CustomerFullName", "TransactionTimestampUtc", "OriginalOffset", "BusinessDate",
        "Direction", "OriginalAmountMinor", "Currency", "IlsAmountMinor", "Category", "Description", "RequiresReview", "IngestedAtUtc",
    ];

    private static readonly string[] IssueColumns =
    [
        "SourceSystem", "TransactionRef", "IssueType", "Outcome", "Reason", "OriginalValue", "CorrectedValue", "RecordContent", "DetectedAtUtc",
    ];

    private const string FindPotentialDuplicatesSql = """
        SELECT n.TransactionRef AS NewRef, o.SourceSystem || ' ' || o.TransactionRef AS MatchedRef
        FROM Transactions n
        JOIN Transactions o
          ON o.CustomerRef = n.CustomerRef AND o.BusinessDate = n.BusinessDate AND o.OriginalAmountMinor = n.OriginalAmountMinor
         AND o.Currency = n.Currency AND o.Direction = n.Direction AND o.SourceSystem <> n.SourceSystem
        WHERE n.SourceSystem = @SourceSystem AND n.TransactionRef IN @Refs
        ORDER BY n.TransactionRef, o.SourceSystem, o.TransactionRef;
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
        var issues = new List<object?[]>();
        int inserted = 0, duplicates = 0, rejected = 0, corrected = 0, potentialDuplicates = 0;

        // 1. Rejections, and same-batch duplicates: only the first occurrence of a reference is a candidate.
        var candidates = new List<RecordResult>();
        var seen = new HashSet<(string, string)>();
        foreach (var record in batch)
        {
            if (record.Transaction is not { } t)
            {
                issues.AddRange(record.Issues.Select(issue => IssueValues(record, issue, record.RawContent, now)));
                rejected++;
            }
            else if (!seen.Add((t.SourceSystem, t.TransactionRef)))
            {
                issues.Add(DuplicateIssue(record, now));
                duplicates++;
            }
            else
            {
                candidates.Add(record);
            }
        }

        // 2. Insert candidates; RETURNING lists exactly the rows inserted, the others already existed.
        var insertedKeys = new HashSet<(string, string)>();
        foreach (var chunk in candidates.Chunk(MaxParametersPerStatement / TransactionColumns.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var command = MultiRowInsert(connection, transaction, "Transactions", TransactionColumns,
                chunk.Select(r => TransactionValues(r.Transaction!, now)),
                "ON CONFLICT (SourceSystem, TransactionRef) DO NOTHING RETURNING SourceSystem, TransactionRef");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                insertedKeys.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var record in candidates)
        {
            if (insertedKeys.Contains((record.SourceSystem, record.TransactionRef!)))
            {
                inserted++;
                if (record.Issues.Count > 0)
                {
                    issues.AddRange(record.Issues.Select(issue => IssueValues(record, issue, null, now)));
                    corrected++;
                }
            }
            else
            {
                issues.Add(DuplicateIssue(record, now));
                duplicates++;
            }
        }

        // 3. Cross-source potential duplicates of the inserted rows, one issue per inserted row listing all its matches.
        foreach (var source in insertedKeys.GroupBy(key => key.Item1, key => key.Item2))
        {
            foreach (var refs in source.Chunk(MaxParametersPerStatement - 1))
            {
                var matches = await connection.QueryAsync<(string NewRef, string MatchedRef)>(
                    FindPotentialDuplicatesSql, new { SourceSystem = source.Key, Refs = refs }, transaction);
                foreach (var match in matches.GroupBy(m => m.NewRef))
                {
                    var matched = string.Join(", ", match.Select(m => m.MatchedRef));
                    var issue = new QualityIssue(IssueTypes.PotentialDuplicate, IssueOutcome.PotentialDuplicate,
                        $"Same customer, business date, amount, currency and direction as {matched}; both kept until reconciliation.",
                        OriginalValue: matched);
                    issues.Add(IssueValues(source.Key, match.Key, issue, null, now));
                    potentialDuplicates++;
                }
            }
        }

        // 4. All quality issues of the batch; at most one per record and issue type.
        foreach (var chunk in issues.Chunk(MaxParametersPerStatement / IssueColumns.Length))
        {
            await using var command = MultiRowInsert(connection, transaction, "DataQualityIssues", IssueColumns, chunk,
                "ON CONFLICT (SourceSystem, TransactionRef, IssueType) DO NOTHING");
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new BatchResult(inserted, duplicates, rejected, corrected, potentialDuplicates);
    }

    /// <summary>
    /// INSERT INTO table (columns) VALUES (@p0, ...), (...) suffix, with one parameter per value.
    /// Built as a plain SqliteCommand: Dapper's DynamicParameters also checks names on every add.
    /// </summary>
    private static SqliteCommand MultiRowInsert(SqliteConnection connection, SqliteTransaction transaction, string table, string[] columns,
        IEnumerable<object?[]> rows, string suffix)
    {
        var sql = new StringBuilder($"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ");
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        var index = 0;
        foreach (var row in rows)
        {
            sql.Append(index == 0 ? "(" : ", (");
            for (var column = 0; column < row.Length; column++)
            {
                var name = "p" + (index * columns.Length + column).ToString(CultureInfo.InvariantCulture);
                sql.Append(column == 0 ? "@" : ", @").Append(name);
                command.Parameters.Add(new SqliteParameter(name, row[column] ?? DBNull.Value));
            }

            sql.Append(')');
            index++;
        }

        command.CommandText = sql.Append(' ').Append(suffix).Append(';').ToString();
        return command;
    }

    private static object?[] DuplicateIssue(RecordResult record, string now) =>
        IssueValues(record, new QualityIssue(IssueTypes.Duplicate, IssueOutcome.Duplicate,
            "Transaction reference already loaded from this source; not inserted again."), record.RawContent, now);

    private static object?[] IssueValues(RecordResult record, QualityIssue issue, string? recordContent, string now) =>
        IssueValues(record.SourceSystem, record.TransactionRef, issue, recordContent, now);

    private static object?[] IssueValues(string sourceSystem, string? transactionRef, QualityIssue issue, string? recordContent, string now) =>
        [sourceSystem, transactionRef, issue.IssueType, OutcomeName(issue.Outcome), issue.Reason, issue.OriginalValue, issue.CorrectedValue, recordContent, now];

    private static string OutcomeName(IssueOutcome outcome) => outcome switch
    {
        IssueOutcome.Rejected => "REJECTED",
        IssueOutcome.Corrected => "CORRECTED",
        IssueOutcome.Duplicate => "DUPLICATE",
        IssueOutcome.PotentialDuplicate => "POTENTIAL_DUPLICATE",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static object?[] TransactionValues(NormalizedTransaction t, string now) =>
    [
        t.SourceSystem,
        t.TransactionRef,
        t.CustomerRef,
        t.CustomerFullName,
        t.TransactionTimestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        FormatOffset(t.TransactionTimestamp.Offset),
        t.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        t.Direction == Direction.Debit ? "DEBIT" : "CREDIT",
        MinorUnits.From(t.OriginalAmount),
        t.Currency,
        MinorUnits.From(t.IlsAmount),
        t.Category,
        t.Description,
        t.RequiresReview ? 1 : 0,
        now,
    ];

    private static string FormatOffset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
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

using System.Globalization;
using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure.Persistence;

/// <summary>
/// Persists one batch in one SQLite transaction with set-based statements. The business decisions are made by
/// <see cref="BatchClassification"/>; this class supplies what only the database can answer and writes the result:
/// multi-row INSERT ... ON CONFLICT DO NOTHING RETURNING for the candidates (rows not returned already existed),
/// one join for cross-source matches of the inserted rows, and multi-row INSERT ... ON CONFLICT DO NOTHING for the issues.
/// Statements are split into chunks of at most <see cref="MaxParametersPerStatement"/> parameters.
/// A transient failure (database busy or locked) retries the whole batch a bounded number of times; any other
/// failure, or the last attempt, is thrown so the run stops.
/// </summary>
public sealed class SqliteTransactionStore(
    SqliteDatabase database, TimeProvider timeProvider, IOptions<RetryOptions> retryOptions, ILogger<SqliteTransactionStore> logger) : ITransactionStore
{
    private readonly RetryOptions _retry = retryOptions.Value;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    /// <summary>
    /// Parameters per multi-row statement, well below SQLite's hard limit of 32,766. Statements with ~32,000 parameters
    /// were observed to be very slow (suspected: linear named-parameter lookup, so quadratic binding); around 2,000
    /// keeps a 1,000-row batch at about 10 statements.
    /// </summary>
    internal const int MaxParametersPerStatement = 2_000;

    /// <summary>Stored rows of another source with the same customer, business date, amount, currency and direction.</summary>
    private const string FindPotentialDuplicatesSql = """
        SELECT n.SourceSystem, n.TransactionRef, o.SourceSystem AS MatchedSourceSystem, o.TransactionRef AS MatchedTransactionRef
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
            catch (SqliteException exception) when (exception.SqliteErrorCode is SqliteBusy or SqliteLocked && attempt < _retry.MaxAttempts)
            {
                logger.LogWarning("Transient database error (code {Code}) on attempt {Attempt} of {MaxAttempts}; retrying the batch",
                    exception.SqliteErrorCode, attempt, _retry.MaxAttempts);
                await Task.Delay(_retry.Delay * attempt, timeProvider, cancellationToken);
            }
        }
    }

    private async Task<BatchResult> SaveBatchOnceAsync(IReadOnlyList<RecordResult> batch, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var classification = new BatchClassification(batch);

        var inserted = await InsertTransactionsAsync(connection, transaction, classification.Candidates, now, cancellationToken);
        classification.ApplyInserted(inserted);
        classification.AddPotentialDuplicates(await FindPotentialDuplicatesAsync(connection, transaction, inserted));
        await InsertIssuesAsync(connection, transaction, classification.Issues, now, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return classification.Result;
    }

    /// <summary>Inserts the candidates; RETURNING lists exactly the rows inserted, the others already existed.</summary>
    private async Task<HashSet<(string SourceSystem, string TransactionRef)>> InsertTransactionsAsync(SqliteConnection connection,
        SqliteTransaction transaction, IReadOnlyList<RecordResult> candidates, string now, CancellationToken cancellationToken)
    {
        var inserted = new HashSet<(string, string)>();
        foreach (var chunk in candidates.Chunk(MaxParametersPerStatement / TransactionRow.Columns.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var command = MultiRowInsert(connection, transaction, "Transactions", TransactionRow.Columns,
                chunk.Select(r => TransactionRow.From(r.Transaction!, now)),
                "ON CONFLICT (SourceSystem, TransactionRef) DO NOTHING RETURNING SourceSystem, TransactionRef");
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                inserted.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        return inserted;
    }

    private async Task<List<PotentialDuplicateMatch>> FindPotentialDuplicatesAsync(SqliteConnection connection,
        SqliteTransaction transaction, IReadOnlySet<(string SourceSystem, string TransactionRef)> inserted)
    {
        var matches = new List<PotentialDuplicateMatch>();
        foreach (var source in inserted.GroupBy(key => key.SourceSystem, key => key.TransactionRef))
        {
            foreach (var refs in source.Chunk(MaxParametersPerStatement - 1))
            {
                matches.AddRange(await connection.QueryAsync<PotentialDuplicateMatch>(
                    FindPotentialDuplicatesSql, new { SourceSystem = source.Key, Refs = refs }, transaction));
            }
        }

        return matches;
    }

    /// <summary>At most one issue per record and issue type (unique index).</summary>
    private async Task InsertIssuesAsync(SqliteConnection connection, SqliteTransaction transaction,
        IReadOnlyList<RecordIssue> issues, string now, CancellationToken cancellationToken)
    {
        foreach (var chunk in issues.Chunk(MaxParametersPerStatement / IssueRow.Columns.Length))
        {
            await using var command = MultiRowInsert(connection, transaction, "DataQualityIssues", IssueRow.Columns,
                chunk.Select(issue => IssueRow.From(issue, now)), "ON CONFLICT (SourceSystem, TransactionRef, IssueType) DO NOTHING");
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// INSERT INTO table (columns) VALUES (@p0, ...), (...) suffix, with one parameter per value.
    /// Built as a plain SqliteCommand: Dapper's DynamicParameters also checks names on every add.
    /// </summary>
    private static SqliteCommand MultiRowInsert<TRow>(SqliteConnection connection, SqliteTransaction transaction, string table,
        Column<TRow>[] columns, IEnumerable<TRow> rows, string suffix)
    {
        var sql = new StringBuilder($"INSERT INTO {table} ({string.Join(", ", columns.Select(c => c.Name))}) VALUES ");
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        var index = 0;
        foreach (var row in rows)
        {
            sql.Append(index == 0 ? "(" : ", (");
            for (var column = 0; column < columns.Length; column++)
            {
                var name = "p" + (index * columns.Length + column).ToString(CultureInfo.InvariantCulture);
                sql.Append(column == 0 ? "@" : ", @").Append(name);
                command.Parameters.Add(new SqliteParameter(name, columns[column].Value(row) ?? DBNull.Value));
            }

            sql.Append(')');
            index++;
        }

        command.CommandText = sql.Append(' ').Append(suffix).Append(';').ToString();
        return command;
    }
}

public sealed class RetryOptions
{
    public int MaxAttempts { get; set; } = 3;
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(200);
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

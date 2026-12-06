using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>A source system adapter: streams normalized records, one at a time.</summary>
public interface ITransactionSource
{
    string SourceSystem { get; }

    IAsyncEnumerable<RecordResult> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Persists one batch atomically: transactions and their quality issues in one database transaction.</summary>
public interface ITransactionStore
{
    Task<BatchResult> SaveBatchAsync(IReadOnlyList<RecordResult> batch, CancellationToken cancellationToken);
}

public sealed record BatchResult(int Inserted, int Duplicates, int Rejected, int Corrected, int PotentialDuplicates);

public sealed class IngestionOptions
{
    public int BatchSize { get; init; } = 1000;
}

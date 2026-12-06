using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>Persists one batch atomically: transactions and their quality issues in one database transaction.</summary>
public interface ITransactionStore
{
    Task<BatchResult> SaveBatchAsync(IReadOnlyList<RecordResult> batch, CancellationToken cancellationToken);
}

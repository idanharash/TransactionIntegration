using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>A source system adapter: streams normalized records, one at a time.</summary>
public interface ITransactionSource
{
    string SourceSystem { get; }

    IAsyncEnumerable<RecordResult> ReadAsync(CancellationToken cancellationToken);
}

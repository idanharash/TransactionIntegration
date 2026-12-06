namespace TransactionIntegration.Core.Ingestion;

/// <summary>Ingests one source in batches and reports what happened to its records.</summary>
public interface IIngestionService
{
    Task<IngestionSummary> IngestAsync(ITransactionSource source, CancellationToken cancellationToken);
}

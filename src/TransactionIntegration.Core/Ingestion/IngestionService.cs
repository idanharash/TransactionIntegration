using Microsoft.Extensions.Logging;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>Streams a source into fixed-size batches and saves them sequentially. A batch failure stops the run.</summary>
public sealed class IngestionService(ITransactionStore store, IngestionOptions options, ILogger<IngestionService> logger)
{
    public async Task<IngestionSummary> IngestAsync(ITransactionSource source, CancellationToken cancellationToken)
    {
        var summary = new IngestionSummary(source.SourceSystem);
        var batch = new List<RecordResult>(options.BatchSize);
        logger.LogInformation("Ingestion of {SourceSystem} started", source.SourceSystem);

        await foreach (var record in source.ReadAsync(cancellationToken))
        {
            batch.Add(record);
            if (batch.Count == options.BatchSize)
            {
                await SaveAsync(batch, summary, cancellationToken);
            }
        }

        if (batch.Count > 0)
        {
            await SaveAsync(batch, summary, cancellationToken);
        }

        logger.LogInformation("Ingestion of {SourceSystem} finished: {Received} records in {Batches} batches", source.SourceSystem, summary.Received, summary.Batches);
        return summary;
    }

    private async Task SaveAsync(List<RecordResult> batch, IngestionSummary summary, CancellationToken cancellationToken)
    {
        var result = await store.SaveBatchAsync(batch, cancellationToken);
        summary.Add(batch.Count, result);
        logger.LogDebug("Batch {Batch} of {SourceSystem} committed: {Count} records", summary.Batches, summary.SourceSystem, batch.Count);
        batch.Clear();
    }
}

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>Streams a source into fixed-size batches and saves them sequentially. A batch that still fails after the store's retries stops the run.</summary>
public sealed class IngestionService(ITransactionStore store, IOptions<IngestionOptions> options, ILogger<IngestionService> logger) : IIngestionService
{
    private readonly int _batchSize = options.Value.BatchSize;

    public async Task<IngestionSummary> IngestAsync(ITransactionSource source, CancellationToken cancellationToken)
    {
        var summary = new IngestionSummary(source.SourceSystem);
        var batch = new List<RecordResult>(_batchSize);
        logger.LogInformation("Ingestion of {SourceSystem} started", source.SourceSystem);

        await foreach (var record in source.ReadAsync(cancellationToken))
        {
            batch.Add(record);
            if (batch.Count == _batchSize)
            {
                summary.Add(batch.Count, await SaveAsync(batch, summary, cancellationToken));
                batch = new List<RecordResult>(_batchSize);
            }
        }

        if (batch.Count > 0)
        {
            summary.Add(batch.Count, await SaveAsync(batch, summary, cancellationToken));
        }

        logger.LogInformation("Ingestion of {SourceSystem} finished: {Received} records in {Batches} batches", source.SourceSystem, summary.Received, summary.Batches);
        return summary;
    }

    /// <summary>Saves one batch and returns its result; it changes neither the batch nor the summary, which it reads only for the log.</summary>
    private async Task<BatchResult> SaveAsync(IReadOnlyList<RecordResult> batch, IngestionSummary summary, CancellationToken cancellationToken)
    {
        BatchResult result;
        try
        {
            result = await store.SaveBatchAsync(batch, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Batch {Batch} of {SourceSystem} failed and was rolled back; {Committed} earlier batches ({Received} records) are committed. Stopping. Re-running the source is safe.",
                summary.Batches + 1, summary.SourceSystem, summary.Batches, summary.Received);
            throw;
        }

        logger.LogDebug("Batch {Batch} of {SourceSystem} committed: {Count} records", summary.Batches + 1, summary.SourceSystem, batch.Count);
        return result;
    }
}

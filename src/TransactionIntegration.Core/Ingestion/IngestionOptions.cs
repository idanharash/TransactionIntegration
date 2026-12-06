namespace TransactionIntegration.Core.Ingestion;

public sealed class IngestionOptions
{
    public int BatchSize { get; init; } = 1000;
}

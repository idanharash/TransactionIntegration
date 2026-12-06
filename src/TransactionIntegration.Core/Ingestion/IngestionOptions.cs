namespace TransactionIntegration.Core.Ingestion;

public sealed class IngestionOptions
{
    public int BatchSize { get; set; } = 1000;
}

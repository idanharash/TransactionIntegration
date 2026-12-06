namespace TransactionIntegration.Core.Ingestion;

public sealed class IngestionSummary(string sourceSystem)
{
    public string SourceSystem { get; } = sourceSystem;
    public int Received { get; private set; }
    public int Inserted { get; private set; }
    public int Duplicates { get; private set; }
    public int Rejected { get; private set; }
    public int Corrected { get; private set; }
    public int PotentialDuplicates { get; private set; }
    public int Batches { get; private set; }

    internal void Add(int received, BatchResult result)
    {
        Received += received;
        Inserted += result.Inserted;
        Duplicates += result.Duplicates;
        Rejected += result.Rejected;
        Corrected += result.Corrected;
        PotentialDuplicates += result.PotentialDuplicates;
        Batches++;
    }
}

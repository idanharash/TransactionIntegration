namespace TransactionIntegration.Core.Ingestion;

public sealed record BatchResult(int Inserted, int Duplicates, int Rejected, int Corrected, int PotentialDuplicates);

namespace TransactionIntegration.Core.Ingestion;

/// <summary>A stored transaction from another source with the same customer, business date, amount, currency and direction.</summary>
public sealed record PotentialDuplicateMatch(string SourceSystem, string TransactionRef, string MatchedSourceSystem, string MatchedTransactionRef);

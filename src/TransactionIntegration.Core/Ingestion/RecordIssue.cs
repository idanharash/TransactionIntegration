using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Ingestion;

/// <summary>A quality issue together with the record it belongs to; <paramref name="RecordContent"/> is set for rejected and duplicate records.</summary>
public sealed record RecordIssue(string SourceSystem, string? TransactionRef, QualityIssue Issue, string? RecordContent);

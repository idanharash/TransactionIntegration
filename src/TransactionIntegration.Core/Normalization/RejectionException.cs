using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Thrown inside normalization only, to stop at the first rejection rule; never escapes a normalizer.</summary>
internal sealed class RejectionException(QualityIssue issue) : Exception(issue.Reason)
{
    public QualityIssue Issue { get; } = issue;

    public static RejectionException Of(string issueType, string reason, string? originalValue = null) =>
        new(new QualityIssue(issueType, IssueOutcome.Rejected, reason, originalValue));
}

using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// The explicit outcome of a business rule: a value with any corrections the rule applied, or a rejection.
/// Expected data quality failures are results, not exceptions.
/// </summary>
public sealed class RuleResult<T>
{
    private readonly T? _value;

    private RuleResult(T? value, QualityIssue? rejection, IReadOnlyList<QualityIssue> corrections)
    {
        _value = value;
        Rejection = rejection;
        Corrections = corrections;
    }

    public QualityIssue? Rejection { get; }

    public IReadOnlyList<QualityIssue> Corrections { get; }

    public bool IsRejected => Rejection is not null;

    /// <summary>The value; reading it from a rejected result is a programming error.</summary>
    public T Value => IsRejected ? throw new InvalidOperationException("A rejected rule result has no value.") : _value!;

    public static RuleResult<T> Accept(T value, params IReadOnlyList<QualityIssue> corrections) => new(value, null, corrections);

    public static RuleResult<T> Reject(string issueType, string reason, string? originalValue = null) =>
        new(default, new QualityIssue(issueType, IssueOutcome.Rejected, reason, originalValue), []);
}

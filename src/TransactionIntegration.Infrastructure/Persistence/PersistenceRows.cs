using System.Globalization;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure.Persistence;

/// <summary>A table column and how to read its value from a typed row; name and value are declared together.</summary>
internal sealed record Column<TRow>(string Name, Func<TRow, object?> Value);

/// <summary>One row of the Transactions table, in its stored representation.</summary>
internal sealed record TransactionRow(
    string SourceSystem,
    string TransactionRef,
    string CustomerRef,
    string CustomerFullName,
    string TransactionTimestampUtc,
    string OriginalOffset,
    string BusinessDate,
    string Direction,
    long OriginalAmountMinor,
    string Currency,
    long IlsAmountMinor,
    string Category,
    string? Description,
    int RequiresReview,
    string IngestedAtUtc)
{
    public static readonly Column<TransactionRow>[] Columns =
    [
        new(nameof(SourceSystem), r => r.SourceSystem),
        new(nameof(TransactionRef), r => r.TransactionRef),
        new(nameof(CustomerRef), r => r.CustomerRef),
        new(nameof(CustomerFullName), r => r.CustomerFullName),
        new(nameof(TransactionTimestampUtc), r => r.TransactionTimestampUtc),
        new(nameof(OriginalOffset), r => r.OriginalOffset),
        new(nameof(BusinessDate), r => r.BusinessDate),
        new(nameof(Direction), r => r.Direction),
        new(nameof(OriginalAmountMinor), r => r.OriginalAmountMinor),
        new(nameof(Currency), r => r.Currency),
        new(nameof(IlsAmountMinor), r => r.IlsAmountMinor),
        new(nameof(Category), r => r.Category),
        new(nameof(Description), r => r.Description),
        new(nameof(RequiresReview), r => r.RequiresReview),
        new(nameof(IngestedAtUtc), r => r.IngestedAtUtc),
    ];

    public static TransactionRow From(NormalizedTransaction t, string ingestedAtUtc) => new(
        t.SourceSystem,
        t.TransactionRef,
        t.CustomerRef,
        t.CustomerFullName,
        t.TransactionTimestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        FormatOffset(t.TransactionTimestamp.Offset),
        t.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        t.Direction == Core.Model.Direction.Debit ? "DEBIT" : "CREDIT",
        MinorUnits.From(t.OriginalAmount),
        t.Currency,
        MinorUnits.From(t.IlsAmount),
        t.Category,
        t.Description,
        t.RequiresReview ? 1 : 0,
        ingestedAtUtc);

    private static string FormatOffset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
}

/// <summary>One row of the DataQualityIssues table, in its stored representation.</summary>
internal sealed record IssueRow(
    string SourceSystem,
    string? TransactionRef,
    string IssueType,
    string Outcome,
    string Reason,
    string? OriginalValue,
    string? CorrectedValue,
    string? RecordContent,
    string DetectedAtUtc)
{
    public static readonly Column<IssueRow>[] Columns =
    [
        new(nameof(SourceSystem), r => r.SourceSystem),
        new(nameof(TransactionRef), r => r.TransactionRef),
        new(nameof(IssueType), r => r.IssueType),
        new(nameof(Outcome), r => r.Outcome),
        new(nameof(Reason), r => r.Reason),
        new(nameof(OriginalValue), r => r.OriginalValue),
        new(nameof(CorrectedValue), r => r.CorrectedValue),
        new(nameof(RecordContent), r => r.RecordContent),
        new(nameof(DetectedAtUtc), r => r.DetectedAtUtc),
    ];

    public static IssueRow From(RecordIssue recordIssue, string detectedAtUtc) => new(
        recordIssue.SourceSystem,
        recordIssue.TransactionRef,
        recordIssue.Issue.IssueType,
        OutcomeName(recordIssue.Issue.Outcome),
        recordIssue.Issue.Reason,
        recordIssue.Issue.OriginalValue,
        recordIssue.Issue.CorrectedValue,
        recordIssue.RecordContent,
        detectedAtUtc);

    private static string OutcomeName(IssueOutcome outcome) => outcome switch
    {
        IssueOutcome.Rejected => "REJECTED",
        IssueOutcome.Corrected => "CORRECTED",
        IssueOutcome.Duplicate => "DUPLICATE",
        IssueOutcome.PotentialDuplicate => "POTENTIAL_DUPLICATE",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}

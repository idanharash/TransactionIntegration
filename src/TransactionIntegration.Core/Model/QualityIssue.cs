namespace TransactionIntegration.Core.Model;

public enum IssueOutcome
{
    Rejected,
    Corrected,
    Duplicate,
    PotentialDuplicate,
}

/// <summary>Specific issue types. Each correction rule has its own type, so one record can carry several corrections.</summary>
public static class IssueTypes
{
    // Rejections
    public const string InvalidRecord = "INVALID_RECORD";
    public const string MissingTransactionRef = "MISSING_TRANSACTION_REF";
    public const string InvalidCustomerRef = "INVALID_CUSTOMER_REF";
    public const string MissingCustomerName = "MISSING_CUSTOMER_NAME";
    public const string MissingFirstName = "MISSING_FIRST_NAME";
    public const string MissingLastName = "MISSING_LAST_NAME";
    public const string InvalidDate = "INVALID_DATE";
    public const string InvalidAmount = "INVALID_AMOUNT";
    public const string InvalidDirection = "INVALID_DIRECTION";
    public const string MissingExchangeRate = "MISSING_EXCHANGE_RATE";

    // Corrections
    public const string UnknownCategory = "UNKNOWN_CATEGORY";
    public const string CurrencyCaseNormalized = "CURRENCY_CASE_NORMALIZED";
    public const string NegativeAmountNormalized = "NEGATIVE_AMOUNT_NORMALIZED";
    public const string AmountStringConverted = "AMOUNT_STRING_CONVERTED";

    // Duplicates
    public const string Duplicate = "DUPLICATE";
    public const string PotentialDuplicate = "POTENTIAL_DUPLICATE";
}

public sealed record QualityIssue(
    string IssueType,
    IssueOutcome Outcome,
    string Reason,
    string? OriginalValue = null,
    string? CorrectedValue = null);

/// <summary>The outcome of normalizing one source record: a transaction (possibly with corrections) or a rejection.</summary>
public sealed record RecordResult(
    string SourceSystem,
    string? TransactionRef,
    string RawContent,
    NormalizedTransaction? Transaction,
    IReadOnlyList<QualityIssue> Issues)
{
    public bool IsRejected => Transaction is null;

    public static RecordResult Accepted(NormalizedTransaction transaction, string rawContent, IReadOnlyList<QualityIssue> corrections) =>
        new(transaction.SourceSystem, transaction.TransactionRef, rawContent, transaction, corrections);

    public static RecordResult Rejected(string sourceSystem, string? transactionRef, string rawContent, QualityIssue rejection) =>
        new(sourceSystem, transactionRef, rawContent, null, [rejection]);
}

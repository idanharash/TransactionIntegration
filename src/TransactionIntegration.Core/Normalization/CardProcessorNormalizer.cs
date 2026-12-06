using System.Globalization;
using System.Text.RegularExpressions;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// Source B rules: the timestamp carries its own offset, which is kept; direction is explicit;
/// the amount may be a number or a numeric string.
/// </summary>
public sealed partial class CardProcessorNormalizer(ITransactionRules rules, ReferenceData reference) : IRecordNormalizer<CardTransactionRecord>
{
    /// <summary>Applies the rules in order and stops at the first rejection.</summary>
    public RecordResult Normalize(SourceRecord<CardTransactionRecord> record)
    {
        var input = record.Input;
        var transactionRef = (input is null ? record.UnreadableTransactionRef : input.TransactionRef)?.Trim();
        transactionRef = string.IsNullOrEmpty(transactionRef) ? null : transactionRef;
        RecordResult Rejected(QualityIssue rejection) => RecordResult.Rejected(SourceSystems.CardProcessor, transactionRef, record.RawContent, rejection);

        if (input is null)
        {
            return Rejected(new QualityIssue(IssueTypes.InvalidRecord, IssueOutcome.Rejected, record.FormatError!));
        }

        if (transactionRef is null)
        {
            return Rejected(new QualityIssue(IssueTypes.MissingTransactionRef, IssueOutcome.Rejected, "Transaction reference is missing."));
        }

        var customerRef = rules.NormalizeCustomerRef(input.CustomerRef);
        if (customerRef.IsRejected) return Rejected(customerRef.Rejection!);

        var fullName = rules.NormalizeFullName(input.FirstName, input.LastName, input.HolderContent);
        if (fullName.IsRejected) return Rejected(fullName.Rejection!);

        var timestamp = ParseTimestamp(input.PostedAt);
        if (timestamp.IsRejected) return Rejected(timestamp.Rejection!);

        var amount = ParseAmount(input.Amount);
        if (amount.IsRejected) return Rejected(amount.Rejection!);

        var direction = ParseDirection(input.Direction);
        if (direction.IsRejected) return Rejected(direction.Rejection!);

        var currency = rules.NormalizeCurrency(input.Currency);
        if (currency.IsRejected) return Rejected(currency.Rejection!);

        var category = rules.MapCategory(input.MerchantMcc, reference.CardMccCategories, "merchant MCC");

        var ils = rules.ToIls(amount.Value, currency.Value.Rate);
        var description = input.MerchantName?.Trim();
        var transaction = new NormalizedTransaction(
            SourceSystems.CardProcessor, transactionRef, customerRef.Value, fullName.Value, timestamp.Value,
            DateOnly.FromDateTime(timestamp.Value.DateTime), // local date in the original offset
            direction.Value, amount.Value, currency.Value.Currency, ils, category.Value,
            string.IsNullOrEmpty(description) ? null : description,
            rules.RequiresReview(direction.Value, ils));
        return RecordResult.Accepted(transaction, record.RawContent, [.. amount.Corrections, .. currency.Corrections, .. category.Corrections]);
    }

    /// <summary>ISO 8601 with an explicit offset or 'Z'. A timestamp without an offset is rejected rather than guessed.</summary>
    private RuleResult<DateTimeOffset> ParseTimestamp(string? value) =>
        value is not null && ExplicitOffset().IsMatch(value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
            ? RuleResult<DateTimeOffset>.Accept(timestamp)
            : RuleResult<DateTimeOffset>.Reject(IssueTypes.InvalidDate, "Timestamp is missing, invalid or has no UTC offset.", value);

    /// <summary>A numeric string is converted (recorded); a negative value becomes positive (recorded).</summary>
    private RuleResult<decimal> ParseAmount(CardAmountValue? value)
    {
        var corrections = new List<QualityIssue>();
        decimal amount;
        switch (value)
        {
            case { Number: { } number }:
                amount = number;
                break;
            case { Text: { } text } when decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount):
                corrections.Add(new QualityIssue(IssueTypes.AmountStringConverted, IssueOutcome.Corrected,
                    "Amount given as a string; converted to a number.", text, amount.ToString(CultureInfo.InvariantCulture)));
                break;
            default:
                return RuleResult<decimal>.Reject(IssueTypes.InvalidAmount, "Amount is missing or not numeric.", value?.Content);
        }

        var precise = rules.RequireMinorUnitPrecision(amount, value.Content);
        if (precise.IsRejected)
        {
            return precise;
        }

        if (amount < 0)
        {
            corrections.Add(new QualityIssue(IssueTypes.NegativeAmountNormalized, IssueOutcome.Corrected,
                "Negative amount with an explicit direction; absolute value used, direction kept.",
                amount.ToString(CultureInfo.InvariantCulture), (-amount).ToString(CultureInfo.InvariantCulture)));
            amount = -amount;
        }

        return RuleResult<decimal>.Accept(amount, corrections);
    }

    private RuleResult<Direction> ParseDirection(string? value) => value?.Trim() switch
    {
        "DEBIT" => RuleResult<Direction>.Accept(Direction.Debit),
        "CREDIT" => RuleResult<Direction>.Accept(Direction.Credit),
        _ => RuleResult<Direction>.Reject(IssueTypes.InvalidDirection, "Direction must be DEBIT or CREDIT.", value),
    };

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex ExplicitOffset();
}

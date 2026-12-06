using System.Globalization;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// Source A rules: dates are dd/MM/yyyy at midnight Asia/Jerusalem; negative amounts are debits; names are "LAST FIRST".
/// </summary>
public sealed class CoreBankingNormalizer(ITransactionRules rules, ReferenceData reference) : IRecordNormalizer<CoreBankingRecord>
{
    private static readonly TimeZoneInfo Jerusalem = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");

    /// <summary>Applies the rules in order and stops at the first rejection.</summary>
    public RecordResult Normalize(SourceRecord<CoreBankingRecord> record)
    {
        var input = record.Input;
        var transactionRef = (input?.TransactionRef ?? record.UnreadableTransactionRef)?.Trim();
        RecordResult Rejected(QualityIssue rejection) =>
            RecordResult.Rejected(SourceSystems.CoreBanking, string.IsNullOrEmpty(transactionRef) ? null : transactionRef, record.RawContent, rejection);

        if (input is null)
        {
            return Rejected(new QualityIssue(IssueTypes.InvalidRecord, IssueOutcome.Rejected, record.FormatError!));
        }

        if (string.IsNullOrEmpty(transactionRef))
        {
            return Rejected(new QualityIssue(IssueTypes.MissingTransactionRef, IssueOutcome.Rejected, "Transaction reference is missing."));
        }

        var customerRef = rules.NormalizeCustomerRef(input.CustomerRef);
        if (customerRef.IsRejected) return Rejected(customerRef.Rejection!);

        var fullName = NormalizeLastFirstName(input.CustomerName);
        if (fullName.IsRejected) return Rejected(fullName.Rejection!);

        var date = ParseDate(input.Date);
        if (date.IsRejected) return Rejected(date.Rejection!);

        var amount = ParseSignedAmount(input.Amount);
        if (amount.IsRejected) return Rejected(amount.Rejection!);

        var currency = rules.NormalizeCurrency(input.Currency);
        if (currency.IsRejected) return Rejected(currency.Rejection!);

        var category = rules.MapCategory(input.TransactionCode, reference.LegacyTransactionCodes, "transaction code");

        var (direction, originalAmount) = amount.Value;
        var ils = rules.ToIls(originalAmount, currency.Value.Rate);
        var transaction = new NormalizedTransaction(
            SourceSystems.CoreBanking, transactionRef, customerRef.Value, fullName.Value, date.Value.Timestamp, date.Value.BusinessDate,
            direction, originalAmount, currency.Value.Currency, ils, category.Value, rules.ToTitleOrNull(input.Description),
            rules.RequiresReview(direction, ils));
        return RecordResult.Accepted(transaction, record.RawContent, [.. currency.Corrections, .. category.Corrections]);
    }

    /// <summary>"LEVI DANA" becomes "Dana Levi". The first word is the last name; the remaining words are the first name.</summary>
    private RuleResult<string> NormalizeLastFirstName(string value)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var last = words.Length > 0 ? words[0] : null;
        var first = words.Length > 1 ? string.Join(' ', words[1..]) : null;
        return rules.NormalizeFullName(first, last, value);
    }

    /// <summary>dd/MM/yyyy at midnight in Asia/Jerusalem, with the offset in effect on that date (DST aware).</summary>
    internal RuleResult<(DateTimeOffset Timestamp, DateOnly BusinessDate)> ParseDate(string value)
    {
        if (!DateOnly.TryParseExact(value.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return RuleResult<(DateTimeOffset, DateOnly)>.Reject(IssueTypes.InvalidDate, "Date is not a valid dd/MM/yyyy date.", value);
        }

        // Israel changes clocks at 02:00, so local midnight always exists and is never ambiguous.
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return RuleResult<(DateTimeOffset, DateOnly)>.Accept((new DateTimeOffset(midnight, Jerusalem.GetUtcOffset(midnight)), date));
    }

    /// <summary>Negative amounts are debits; zero or positive amounts are credits.</summary>
    private RuleResult<(Direction Direction, decimal Amount)> ParseSignedAmount(string value)
    {
        if (!decimal.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            return RuleResult<(Direction, decimal)>.Reject(IssueTypes.InvalidAmount, "Amount is not a valid number.", value);
        }

        var precise = rules.RequireMinorUnitPrecision(amount, value);
        if (precise.IsRejected)
        {
            return RuleResult<(Direction, decimal)>.Reject(precise.Rejection!.IssueType, precise.Rejection.Reason, value);
        }

        return RuleResult<(Direction, decimal)>.Accept(amount < 0 ? (Direction.Debit, -amount) : (Direction.Credit, amount));
    }
}

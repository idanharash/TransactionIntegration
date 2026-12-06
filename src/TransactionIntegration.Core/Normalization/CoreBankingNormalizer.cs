using System.Globalization;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// Source A: semicolon-delimited line
/// TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR.
/// Dates are dd/MM/yyyy at midnight Asia/Jerusalem; negative amounts are debits; names are "LAST FIRST".
/// </summary>
public sealed class CoreBankingNormalizer(ReferenceData reference)
{
    public const string ExpectedHeader = "TXN_NO;CUST_NO;CUST_NAME;BRANCH;TXN_DATE;AMOUNT;CCY;TXN_CODE;DESCR";
    private const int FieldCount = 9;

    private static readonly TimeZoneInfo Jerusalem = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");

    /// <summary>Applies the rules in order and stops at the first rejection.</summary>
    public RecordResult Normalize(string line)
    {
        var fields = line.Split(';');
        var transactionRef = fields[0].Trim();
        RecordResult Rejected(QualityIssue rejection) =>
            RecordResult.Rejected(SourceSystems.CoreBanking, transactionRef.Length == 0 ? null : transactionRef, line, rejection);

        if (fields.Length != FieldCount)
        {
            return Rejected(new QualityIssue(IssueTypes.InvalidRecord, IssueOutcome.Rejected, $"Expected {FieldCount} fields, found {fields.Length}."));
        }

        if (transactionRef.Length == 0)
        {
            return Rejected(new QualityIssue(IssueTypes.MissingTransactionRef, IssueOutcome.Rejected, "Transaction reference is missing."));
        }

        var customerRef = BusinessRules.NormalizeCustomerRef(fields[1]);
        if (customerRef.IsRejected) return Rejected(customerRef.Rejection!);

        var fullName = NormalizeLastFirstName(fields[2]);
        if (fullName.IsRejected) return Rejected(fullName.Rejection!);

        var date = ParseDate(fields[4]);
        if (date.IsRejected) return Rejected(date.Rejection!);

        var amount = ParseSignedAmount(fields[5]);
        if (amount.IsRejected) return Rejected(amount.Rejection!);

        var currency = BusinessRules.NormalizeCurrency(fields[6], reference);
        if (currency.IsRejected) return Rejected(currency.Rejection!);

        var category = BusinessRules.MapCategory(fields[7], reference.LegacyTransactionCodes, "transaction code");

        var (direction, originalAmount) = amount.Value;
        var ils = BusinessRules.ToIls(originalAmount, currency.Value.Rate);
        var transaction = new NormalizedTransaction(
            SourceSystems.CoreBanking, transactionRef, customerRef.Value, fullName.Value, date.Value.Timestamp, date.Value.BusinessDate,
            direction, originalAmount, currency.Value.Currency, ils, category.Value, BusinessRules.ToTitleOrNull(fields[8]),
            BusinessRules.RequiresReview(direction, ils));
        return RecordResult.Accepted(transaction, line, [.. currency.Corrections, .. category.Corrections]);
    }

    /// <summary>"LEVI DANA" becomes "Dana Levi". The first word is the last name; the remaining words are the first name.</summary>
    internal static RuleResult<string> NormalizeLastFirstName(string value)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var last = words.Length > 0 ? words[0] : null;
        var first = words.Length > 1 ? string.Join(' ', words[1..]) : null;
        return BusinessRules.NormalizeFullName(first, last, value);
    }

    /// <summary>dd/MM/yyyy at midnight in Asia/Jerusalem, with the offset in effect on that date (DST aware).</summary>
    internal static RuleResult<(DateTimeOffset Timestamp, DateOnly BusinessDate)> ParseDate(string value)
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
    internal static RuleResult<(Direction Direction, decimal Amount)> ParseSignedAmount(string value)
    {
        if (!decimal.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            return RuleResult<(Direction, decimal)>.Reject(IssueTypes.InvalidAmount, "Amount is not a valid number.", value);
        }

        var precise = BusinessRules.RequireMinorUnitPrecision(amount, value);
        if (precise.IsRejected)
        {
            return RuleResult<(Direction, decimal)>.Reject(precise.Rejection!.IssueType, precise.Rejection.Reason, value);
        }

        return RuleResult<(Direction, decimal)>.Accept(amount < 0 ? (Direction.Debit, -amount) : (Direction.Credit, amount));
    }
}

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

    public RecordResult Normalize(string line)
    {
        var fields = line.Split(';');
        var transactionRef = fields[0].Trim();
        var refOrNull = transactionRef.Length == 0 ? null : transactionRef;
        try
        {
            if (fields.Length != FieldCount)
            {
                throw RejectionException.Of(IssueTypes.InvalidRecord, $"Expected {FieldCount} fields, found {fields.Length}.");
            }

            if (refOrNull is null)
            {
                throw RejectionException.Of(IssueTypes.MissingTransactionRef, "Transaction reference is missing.");
            }

            var corrections = new List<QualityIssue>();
            var customerRef = BusinessRules.NormalizeCustomerRef(fields[1]);
            var fullName = NormalizeLastFirstName(fields[2]);
            var (timestamp, businessDate) = ParseDate(fields[4]);
            var (direction, amount) = ParseSignedAmount(fields[5]);
            var (currency, rate) = BusinessRules.NormalizeCurrency(fields[6], reference, corrections);
            var ils = BusinessRules.ToIls(amount, rate);
            var category = BusinessRules.MapCategory(fields[7], reference.LegacyTransactionCodes, "transaction code", corrections);

            var transaction = new NormalizedTransaction(
                SourceSystems.CoreBanking, transactionRef, customerRef, fullName, timestamp, businessDate,
                direction, amount, currency, ils, category, BusinessRules.ToTitleOrNull(fields[8]),
                BusinessRules.RequiresReview(direction, ils));
            return RecordResult.Accepted(transaction, line, corrections);
        }
        catch (RejectionException rejection)
        {
            return RecordResult.Rejected(SourceSystems.CoreBanking, refOrNull, line, rejection.Issue);
        }
    }

    /// <summary>"LEVI DANA" becomes "Dana Levi". The first word is the last name; the remaining words are the first name.</summary>
    internal static string NormalizeLastFirstName(string value)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var last = words.Length > 0 ? words[0] : null;
        var first = words.Length > 1 ? string.Join(' ', words[1..]) : null;
        return BusinessRules.NormalizeFullName(first, last, value);
    }

    /// <summary>dd/MM/yyyy at midnight in Asia/Jerusalem, with the offset in effect on that date (DST aware).</summary>
    internal static (DateTimeOffset Timestamp, DateOnly BusinessDate) ParseDate(string value)
    {
        if (!DateOnly.TryParseExact(value.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw RejectionException.Of(IssueTypes.InvalidDate, "Date is not a valid dd/MM/yyyy date.", value);
        }

        // Israel changes clocks at 02:00, so local midnight always exists and is never ambiguous.
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return (new DateTimeOffset(midnight, Jerusalem.GetUtcOffset(midnight)), date);
    }

    internal static (Direction Direction, decimal Amount) ParseSignedAmount(string value)
    {
        if (!decimal.TryParse(value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            throw RejectionException.Of(IssueTypes.InvalidAmount, "Amount is not a valid number.", value);
        }

        BusinessRules.EnsureMinorUnitPrecision(amount, value);
        return amount < 0 ? (Direction.Debit, -amount) : (Direction.Credit, amount);
    }
}

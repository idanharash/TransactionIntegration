using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>
/// Source B: one element of the card processor API response. The timestamp carries its own offset, which is kept;
/// direction is explicit; the amount may be a number or a numeric string.
/// </summary>
public sealed partial class CardProcessorNormalizer(ReferenceData reference)
{
    public RecordResult Normalize(JsonElement element)
    {
        var raw = element.GetRawText();
        string? transactionRef = null;
        try
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw RejectionException.Of(IssueTypes.InvalidRecord, "Record is not a JSON object.");
            }

            transactionRef = String(element, "transactionId")?.Trim();
            if (string.IsNullOrEmpty(transactionRef))
            {
                transactionRef = null;
                throw RejectionException.Of(IssueTypes.MissingTransactionRef, "Transaction reference is missing.");
            }

            var corrections = new List<QualityIssue>();
            var account = Child(element, "account");
            var customerRef = BusinessRules.NormalizeCustomerRef(account is { } a ? String(a, "customerRef") : null);
            var holder = account is { } acc ? Child(acc, "holder") : null;
            var fullName = BusinessRules.NormalizeFullName(
                holder is { } h1 ? String(h1, "firstName") : null,
                holder is { } h2 ? String(h2, "lastName") : null,
                holder?.GetRawText());
            var timestamp = ParseTimestamp(String(element, "postedAt"));

            var amountObject = Child(element, "amount");
            var amount = ParseAmount(amountObject is { } am ? Property(am, "value") : null, corrections);
            var direction = ParseDirection(amountObject is { } ad ? String(ad, "direction") : null);
            var (currency, rate) = BusinessRules.NormalizeCurrency(amountObject is { } ac ? String(ac, "currency") : null, reference, corrections);
            var ils = BusinessRules.ToIls(amount, rate);

            var merchant = Child(element, "merchant");
            var category = BusinessRules.MapCategory(merchant is { } m1 ? String(m1, "mcc") : null, reference.CardMccCategories, "merchant MCC", corrections);
            var description = merchant is { } m2 ? String(m2, "name")?.Trim() : null;

            var transaction = new NormalizedTransaction(
                SourceSystems.CardProcessor, transactionRef, customerRef, fullName, timestamp,
                DateOnly.FromDateTime(timestamp.DateTime), // local date in the original offset
                direction, amount, currency, ils, category, string.IsNullOrEmpty(description) ? null : description,
                BusinessRules.RequiresReview(direction, ils));
            return RecordResult.Accepted(transaction, raw, corrections);
        }
        catch (RejectionException rejection)
        {
            return RecordResult.Rejected(SourceSystems.CardProcessor, transactionRef, raw, rejection.Issue);
        }
    }

    /// <summary>ISO 8601 with an explicit offset or 'Z'. A timestamp without an offset is rejected rather than guessed.</summary>
    internal static DateTimeOffset ParseTimestamp(string? value)
    {
        if (value is null || !ExplicitOffset().IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
        {
            throw RejectionException.Of(IssueTypes.InvalidDate, "Timestamp is missing, invalid or has no UTC offset.", value);
        }

        return timestamp;
    }

    /// <summary>A numeric string is converted (and recorded); a negative value becomes positive (and is recorded).</summary>
    internal static decimal ParseAmount(JsonElement? value, ICollection<QualityIssue> corrections)
    {
        decimal amount;
        switch (value)
        {
            case { ValueKind: JsonValueKind.Number } number when number.TryGetDecimal(out amount):
                break;
            case { ValueKind: JsonValueKind.String } text
                when decimal.TryParse(text.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount):
                corrections.Add(new QualityIssue(IssueTypes.AmountStringConverted, IssueOutcome.Corrected,
                    "Amount given as a string; converted to a number.", text.GetString(), amount.ToString(CultureInfo.InvariantCulture)));
                break;
            default:
                throw RejectionException.Of(IssueTypes.InvalidAmount, "Amount is missing or not numeric.", value?.GetRawText());
        }

        BusinessRules.EnsureMinorUnitPrecision(amount, value?.GetRawText());
        if (amount < 0)
        {
            corrections.Add(new QualityIssue(IssueTypes.NegativeAmountNormalized, IssueOutcome.Corrected,
                "Negative amount with an explicit direction; absolute value used, direction kept.",
                amount.ToString(CultureInfo.InvariantCulture), (-amount).ToString(CultureInfo.InvariantCulture)));
            amount = -amount;
        }

        return amount;
    }

    internal static Direction ParseDirection(string? value) => value?.Trim() switch
    {
        "DEBIT" => Direction.Debit,
        "CREDIT" => Direction.Credit,
        _ => throw RejectionException.Of(IssueTypes.InvalidDirection, "Direction must be DEBIT or CREDIT.", value),
    };

    private static JsonElement? Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    private static JsonElement? Child(JsonElement parent, string name) => Property(parent, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.Object } child => child,
        _ => throw RejectionException.Of(IssueTypes.InvalidRecord, $"Field '{name}' is not an object."),
    };

    private static string? String(JsonElement parent, string name) => Property(parent, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        _ => throw RejectionException.Of(IssueTypes.InvalidRecord, $"Field '{name}' is not a string."),
    };

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex ExplicitOffset();
}

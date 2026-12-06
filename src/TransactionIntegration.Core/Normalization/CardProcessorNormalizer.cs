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
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Maps the element to a typed DTO, then applies the rules in order and stops at the first rejection.</summary>
    public RecordResult Normalize(JsonElement element)
    {
        var raw = element.GetRawText();
        var dto = ReadDto(element);
        var transactionRef = (dto?.TransactionId ?? TransactionIdOf(element))?.Trim();
        transactionRef = string.IsNullOrEmpty(transactionRef) ? null : transactionRef;
        RecordResult Rejected(QualityIssue rejection) => RecordResult.Rejected(SourceSystems.CardProcessor, transactionRef, raw, rejection);

        if (dto is null)
        {
            return Rejected(new QualityIssue(IssueTypes.InvalidRecord, IssueOutcome.Rejected, "Record does not match the card transaction format."));
        }

        if (transactionRef is null)
        {
            return Rejected(new QualityIssue(IssueTypes.MissingTransactionRef, IssueOutcome.Rejected, "Transaction reference is missing."));
        }

        var customerRef = BusinessRules.NormalizeCustomerRef(dto.Account?.CustomerRef);
        if (customerRef.IsRejected) return Rejected(customerRef.Rejection!);

        var holder = dto.Account?.Holder;
        var fullName = BusinessRules.NormalizeFullName(holder?.FirstName, holder?.LastName, HolderText(element));
        if (fullName.IsRejected) return Rejected(fullName.Rejection!);

        var timestamp = ParseTimestamp(dto.PostedAt);
        if (timestamp.IsRejected) return Rejected(timestamp.Rejection!);

        var amount = ParseAmount(dto.Amount?.Value);
        if (amount.IsRejected) return Rejected(amount.Rejection!);

        var direction = ParseDirection(dto.Amount?.Direction);
        if (direction.IsRejected) return Rejected(direction.Rejection!);

        var currency = BusinessRules.NormalizeCurrency(dto.Amount?.Currency, reference);
        if (currency.IsRejected) return Rejected(currency.Rejection!);

        var category = BusinessRules.MapCategory(dto.Merchant?.Mcc, reference.CardMccCategories, "merchant MCC");

        var ils = BusinessRules.ToIls(amount.Value, currency.Value.Rate);
        var description = dto.Merchant?.Name?.Trim();
        var transaction = new NormalizedTransaction(
            SourceSystems.CardProcessor, transactionRef, customerRef.Value, fullName.Value, timestamp.Value,
            DateOnly.FromDateTime(timestamp.Value.DateTime), // local date in the original offset
            direction.Value, amount.Value, currency.Value.Currency, ils, category.Value,
            string.IsNullOrEmpty(description) ? null : description,
            BusinessRules.RequiresReview(direction.Value, ils));
        return RecordResult.Accepted(transaction, raw, [.. amount.Corrections, .. currency.Corrections, .. category.Corrections]);
    }

    /// <summary>ISO 8601 with an explicit offset or 'Z'. A timestamp without an offset is rejected rather than guessed.</summary>
    internal static RuleResult<DateTimeOffset> ParseTimestamp(string? value) =>
        value is not null && ExplicitOffset().IsMatch(value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp)
            ? RuleResult<DateTimeOffset>.Accept(timestamp)
            : RuleResult<DateTimeOffset>.Reject(IssueTypes.InvalidDate, "Timestamp is missing, invalid or has no UTC offset.", value);

    /// <summary>A numeric string is converted (recorded); a negative value becomes positive (recorded).</summary>
    internal static RuleResult<decimal> ParseAmount(JsonElement? value)
    {
        var corrections = new List<QualityIssue>();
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
                return RuleResult<decimal>.Reject(IssueTypes.InvalidAmount, "Amount is missing or not numeric.", value?.GetRawText());
        }

        var precise = BusinessRules.RequireMinorUnitPrecision(amount, value?.GetRawText());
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

    internal static RuleResult<Direction> ParseDirection(string? value) => value?.Trim() switch
    {
        "DEBIT" => RuleResult<Direction>.Accept(Direction.Debit),
        "CREDIT" => RuleResult<Direction>.Accept(Direction.Credit),
        _ => RuleResult<Direction>.Reject(IssueTypes.InvalidDirection, "Direction must be DEBIT or CREDIT.", value),
    };

    /// <summary>
    /// The JSON serializer reports a shape mismatch only by throwing; that is caught here, at the parsing boundary,
    /// and becomes an INVALID_RECORD result.
    /// </summary>
    private static CardTransactionDto? ReadDto(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return element.Deserialize<CardTransactionDto>(JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TransactionIdOf(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("transactionId", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;

    /// <summary>The holder object as received, kept as the original value of a name rejection.</summary>
    private static string? HolderText(JsonElement element) =>
        element.TryGetProperty("account", out var account) && account.ValueKind == JsonValueKind.Object
            && account.TryGetProperty("holder", out var holder) && holder.ValueKind == JsonValueKind.Object
            ? holder.GetRawText()
            : null;

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex ExplicitOffset();

    // The card processor API response, as typed DTOs.
    private sealed record CardTransactionDto(string? TransactionId, AccountDto? Account, string? PostedAt, AmountDto? Amount, MerchantDto? Merchant);

    private sealed record AccountDto(string? CustomerRef, string? CountryCode, HolderDto? Holder);

    private sealed record HolderDto(string? FirstName, string? LastName);

    private sealed record AmountDto(JsonElement? Value, string? Currency, string? Direction);

    private sealed record MerchantDto(string? Name, string? Mcc);
}

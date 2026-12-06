using System.Globalization;
using System.Text.RegularExpressions;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Rules shared by all sources. Pure functions; rejection rules throw <see cref="RejectionException"/>.</summary>
public static partial class BusinessRules
{
    public const decimal ReviewThresholdIls = 10_000m;
    public const string UnknownCategory = "UNKNOWN";

    private static readonly TextInfo TitleCase = CultureInfo.InvariantCulture.TextInfo;

    /// <summary>Legacy "0012345" and card "CUST-12345" both become "CUST-12345".</summary>
    public static string NormalizeCustomerRef(string? value)
    {
        var trimmed = value?.Trim().ToUpperInvariant() ?? "";
        var digits = trimmed.StartsWith("CUST-", StringComparison.Ordinal) ? trimmed[5..] : trimmed;
        if (!DigitsOnly().IsMatch(digits))
        {
            throw RejectionException.Of(IssueTypes.InvalidCustomerRef, "Customer reference is missing or not numeric.", value);
        }

        var number = digits.TrimStart('0');
        if (number.Length == 0)
        {
            throw RejectionException.Of(IssueTypes.InvalidCustomerRef, "Customer reference has no non-zero digits.", value);
        }

        return "CUST-" + number;
    }

    /// <summary>Builds "First Last" in title case. Rejects a missing first or last name.</summary>
    public static string NormalizeFullName(string? firstName, string? lastName, string? originalValue)
    {
        var first = CollapseSpaces(firstName);
        var last = CollapseSpaces(lastName);
        if (first.Length == 0 && last.Length == 0)
        {
            throw RejectionException.Of(IssueTypes.MissingCustomerName, "Customer name is missing.", originalValue);
        }

        if (first.Length == 0)
        {
            throw RejectionException.Of(IssueTypes.MissingFirstName, "Customer first name is missing.", originalValue);
        }

        if (last.Length == 0)
        {
            throw RejectionException.Of(IssueTypes.MissingLastName, "Customer last name is missing.", originalValue);
        }

        return $"{ToTitle(first)} {ToTitle(last)}";
    }

    /// <summary>Uppercases the currency (recording a correction) and returns its ILS rate; rejects a currency without a rate.</summary>
    public static (string Currency, decimal Rate) NormalizeCurrency(string? value, ReferenceData reference, ICollection<QualityIssue> corrections)
    {
        var trimmed = value?.Trim() ?? "";
        var upper = trimmed.ToUpperInvariant();
        if (!reference.ExchangeRatesToIls.TryGetValue(upper, out var rate))
        {
            throw RejectionException.Of(IssueTypes.MissingExchangeRate, $"No exchange rate to ILS for currency '{trimmed}'.", value);
        }

        if (upper != trimmed)
        {
            corrections.Add(new QualityIssue(IssueTypes.CurrencyCaseNormalized, IssueOutcome.Corrected, "Currency code normalized to uppercase.", value, upper));
        }

        return (upper, rate);
    }

    /// <summary>The amount must fit the two-decimal minor unit assumed for every supported currency.</summary>
    public static void EnsureMinorUnitPrecision(decimal amount, string? originalValue)
    {
        if (decimal.Round(amount, 2) != amount)
        {
            throw RejectionException.Of(IssueTypes.InvalidAmount, "Amount has more than two decimal places.", originalValue);
        }
    }

    /// <summary>Converts to ILS once per transaction, rounded to 2 decimals, midpoint away from zero.</summary>
    public static decimal ToIls(decimal amount, decimal rate) =>
        decimal.Round(amount * rate, 2, MidpointRounding.AwayFromZero);

    public static bool RequiresReview(Direction direction, decimal ilsAmount) =>
        direction == Direction.Debit && ilsAmount > ReviewThresholdIls;

    /// <summary>Maps a source code to a category, or UNKNOWN with a recorded correction.</summary>
    public static string MapCategory(string? code, IReadOnlyDictionary<string, string> mapping, string codeName, ICollection<QualityIssue> corrections)
    {
        var trimmed = code?.Trim() ?? "";
        if (mapping.TryGetValue(trimmed, out var category))
        {
            return category;
        }

        var reason = trimmed.Length == 0 ? $"{codeName} is missing; category set to {UnknownCategory}." : $"Unknown {codeName} '{trimmed}'; category set to {UnknownCategory}.";
        corrections.Add(new QualityIssue(IssueTypes.UnknownCategory, IssueOutcome.Corrected, reason, code, UnknownCategory));
        return UnknownCategory;
    }

    public static string? ToTitleOrNull(string? value)
    {
        var collapsed = CollapseSpaces(value);
        return collapsed.Length == 0 ? null : ToTitle(collapsed);
    }

    private static string ToTitle(string value) => TitleCase.ToTitleCase(value.ToLowerInvariant());

    private static string CollapseSpaces(string? value) =>
        string.Join(' ', (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex DigitsOnly();
}

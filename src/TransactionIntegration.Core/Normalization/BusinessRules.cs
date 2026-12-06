using System.Globalization;
using System.Text.RegularExpressions;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Rules shared by all sources. Pure functions: each returns an explicit <see cref="RuleResult{T}"/>.</summary>
public static partial class BusinessRules
{
    public const decimal ReviewThresholdIls = 10_000m;
    public const string UnknownCategory = "UNKNOWN";

    private static readonly TextInfo TitleCase = CultureInfo.InvariantCulture.TextInfo;

    /// <summary>Legacy "0012345" and card "CUST-12345" both become "CUST-12345".</summary>
    public static RuleResult<string> NormalizeCustomerRef(string? value)
    {
        var trimmed = value?.Trim().ToUpperInvariant() ?? "";
        var digits = trimmed.StartsWith("CUST-", StringComparison.Ordinal) ? trimmed[5..] : trimmed;
        if (!DigitsOnly().IsMatch(digits))
        {
            return RuleResult<string>.Reject(IssueTypes.InvalidCustomerRef, "Customer reference is missing or not numeric.", value);
        }

        var number = digits.TrimStart('0');
        return number.Length == 0
            ? RuleResult<string>.Reject(IssueTypes.InvalidCustomerRef, "Customer reference has no non-zero digits.", value)
            : RuleResult<string>.Accept("CUST-" + number);
    }

    /// <summary>Builds "First Last" in title case. Rejects a missing first or last name.</summary>
    public static RuleResult<string> NormalizeFullName(string? firstName, string? lastName, string? originalValue)
    {
        var first = CollapseSpaces(firstName);
        var last = CollapseSpaces(lastName);
        return (first.Length, last.Length) switch
        {
            (0, 0) => RuleResult<string>.Reject(IssueTypes.MissingCustomerName, "Customer name is missing.", originalValue),
            (0, _) => RuleResult<string>.Reject(IssueTypes.MissingFirstName, "Customer first name is missing.", originalValue),
            (_, 0) => RuleResult<string>.Reject(IssueTypes.MissingLastName, "Customer last name is missing.", originalValue),
            _ => RuleResult<string>.Accept($"{ToTitle(first)} {ToTitle(last)}"),
        };
    }

    /// <summary>Uppercases the currency (a recorded correction) and finds its ILS rate; rejects a currency without a rate.</summary>
    public static RuleResult<(string Currency, decimal Rate)> NormalizeCurrency(string? value, ReferenceData reference)
    {
        var trimmed = value?.Trim() ?? "";
        var upper = trimmed.ToUpperInvariant();
        if (!reference.ExchangeRatesToIls.TryGetValue(upper, out var rate))
        {
            return RuleResult<(string, decimal)>.Reject(IssueTypes.MissingExchangeRate, $"No exchange rate to ILS for currency '{trimmed}'.", value);
        }

        return upper == trimmed
            ? RuleResult<(string, decimal)>.Accept((upper, rate))
            : RuleResult<(string, decimal)>.Accept((upper, rate),
                new QualityIssue(IssueTypes.CurrencyCaseNormalized, IssueOutcome.Corrected, "Currency code normalized to uppercase.", value, upper));
    }

    /// <summary>The amount must fit the two-decimal minor unit assumed for every supported currency.</summary>
    public static RuleResult<decimal> RequireMinorUnitPrecision(decimal amount, string? originalValue) =>
        decimal.Round(amount, 2) == amount
            ? RuleResult<decimal>.Accept(amount)
            : RuleResult<decimal>.Reject(IssueTypes.InvalidAmount, "Amount has more than two decimal places.", originalValue);

    /// <summary>Converts to ILS once per transaction, rounded to 2 decimals, midpoint away from zero.</summary>
    public static decimal ToIls(decimal amount, decimal rate) =>
        decimal.Round(amount * rate, 2, MidpointRounding.AwayFromZero);

    public static bool RequiresReview(Direction direction, decimal ilsAmount) =>
        direction == Direction.Debit && ilsAmount > ReviewThresholdIls;

    /// <summary>Maps a source code to a category, or to UNKNOWN with a recorded correction. Never rejects.</summary>
    public static RuleResult<string> MapCategory(string? code, IReadOnlyDictionary<string, string> mapping, string codeName)
    {
        var trimmed = code?.Trim() ?? "";
        if (mapping.TryGetValue(trimmed, out var category))
        {
            return RuleResult<string>.Accept(category);
        }

        var reason = trimmed.Length == 0 ? $"{codeName} is missing; category set to {UnknownCategory}." : $"Unknown {codeName} '{trimmed}'; category set to {UnknownCategory}.";
        return RuleResult<string>.Accept(UnknownCategory,
            new QualityIssue(IssueTypes.UnknownCategory, IssueOutcome.Corrected, reason, code, UnknownCategory));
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

using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Core.Normalization;

/// <summary>Normalization rules shared by every source. Each rule returns an explicit <see cref="RuleResult{T}"/>; none throws for bad data.</summary>
public interface ITransactionRules
{
    /// <summary>Legacy "0012345" and card "CUST-12345" both become "CUST-12345".</summary>
    RuleResult<string> NormalizeCustomerRef(string? value);

    /// <summary>Builds "First Last" in title case. Rejects a missing first or last name.</summary>
    RuleResult<string> NormalizeFullName(string? firstName, string? lastName, string? originalValue);

    /// <summary>Uppercases the currency (a recorded correction) and finds its ILS rate; rejects a currency without a rate.</summary>
    RuleResult<(string Currency, decimal Rate)> NormalizeCurrency(string? value);

    /// <summary>The amount must fit the two-decimal minor unit assumed for every supported currency.</summary>
    RuleResult<decimal> RequireMinorUnitPrecision(decimal amount, string? originalValue);

    /// <summary>Maps a source code to a category, or to UNKNOWN with a recorded correction. Never rejects.</summary>
    RuleResult<string> MapCategory(string? code, IReadOnlyDictionary<string, string> mapping, string codeName);

    /// <summary>Converts to ILS once per transaction, rounded to 2 decimals, midpoint away from zero.</summary>
    decimal ToIls(decimal amount, decimal rate);

    bool RequiresReview(Direction direction, decimal ilsAmount);

    string? ToTitleOrNull(string? value);
}

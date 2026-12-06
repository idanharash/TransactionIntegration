namespace TransactionIntegration.Core.Model;

/// <summary>Reference data loaded once at startup from an external JSON file.</summary>
public sealed class ReferenceData
{
    public required IReadOnlyDictionary<string, decimal> ExchangeRatesToIls { get; init; }
    public required IReadOnlyDictionary<string, string> LegacyTransactionCodes { get; init; }
    public required IReadOnlyDictionary<string, string> CardMccCategories { get; init; }
}

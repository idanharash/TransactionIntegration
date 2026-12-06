using System.Text.Json;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure;

/// <summary>Loads and validates the reference data file (exchange rates and category mappings).</summary>
public sealed class ReferenceDataLoader(string filePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record ReferenceDataFile(
        Dictionary<string, decimal>? ExchangeRatesToIls,
        Dictionary<string, string>? LegacyTransactionCodes,
        Dictionary<string, string>? CardMccCategories);

    public ReferenceData Load()
    {
        using var stream = File.OpenRead(filePath);
        var file = JsonSerializer.Deserialize<ReferenceDataFile>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Reference data file {filePath} is empty.");

        return new ReferenceData
        {
            ExchangeRatesToIls = Required(file.ExchangeRatesToIls, "exchangeRatesToIls"),
            LegacyTransactionCodes = Required(file.LegacyTransactionCodes, "legacyTransactionCodes"),
            CardMccCategories = Required(file.CardMccCategories, "cardMccCategories"),
        };
    }

    private Dictionary<string, T> Required<T>(Dictionary<string, T>? section, string name) =>
        section is { Count: > 0 } ? section : throw new InvalidDataException($"Reference data file {filePath} has no '{name}' entries.");
}

using System.Text.Json;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure;

/// <summary>Loads and validates the reference data file (exchange rates and category mappings).</summary>
public sealed class ReferenceDataLoader(IOptions<ReferenceDataOptions> options)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record ReferenceDataFile(
        Dictionary<string, decimal>? ExchangeRatesToIls,
        Dictionary<string, string>? LegacyTransactionCodes,
        Dictionary<string, string>? CardMccCategories);

    public ReferenceData Load()
    {
        var filePath = FilePaths.RequireExisting(options.Value.FilePath);
        using var stream = File.OpenRead(filePath);
        var file = JsonSerializer.Deserialize<ReferenceDataFile>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Reference data file {filePath} is empty.");

        return new ReferenceData
        {
            ExchangeRatesToIls = Required(file.ExchangeRatesToIls, "exchangeRatesToIls", filePath),
            LegacyTransactionCodes = Required(file.LegacyTransactionCodes, "legacyTransactionCodes", filePath),
            CardMccCategories = Required(file.CardMccCategories, "cardMccCategories", filePath),
        };
    }

    private Dictionary<string, T> Required<T>(Dictionary<string, T>? section, string name, string filePath) =>
        section is { Count: > 0 } ? section : throw new InvalidDataException($"Reference data file {filePath} has no '{name}' entries.");
}

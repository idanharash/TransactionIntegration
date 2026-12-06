using System.Text.Json;
using TransactionIntegration.Core.Model;

namespace TransactionIntegration.Infrastructure;

public static class ReferenceDataLoader
{
    private sealed record ReferenceDataFile(
        Dictionary<string, decimal>? ExchangeRatesToIls,
        Dictionary<string, string>? LegacyTransactionCodes,
        Dictionary<string, string>? CardMccCategories);

    public static ReferenceData Load(string path)
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<ReferenceDataFile>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"Reference data file {path} is empty.");

        return new ReferenceData
        {
            ExchangeRatesToIls = Required(file.ExchangeRatesToIls, "exchangeRatesToIls", path),
            LegacyTransactionCodes = Required(file.LegacyTransactionCodes, "legacyTransactionCodes", path),
            CardMccCategories = Required(file.CardMccCategories, "cardMccCategories", path),
        };
    }

    private static Dictionary<string, T> Required<T>(Dictionary<string, T>? section, string name, string path) =>
        section is { Count: > 0 } ? section : throw new InvalidDataException($"Reference data file {path} has no '{name}' entries.");
}

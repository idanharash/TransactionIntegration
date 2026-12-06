using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>
/// Adapter for Source B, the card processor API: a saved API response (a JSON array), streamed element by element.
/// It owns everything specific to that API (file access, JSON, the provider's DTOs) and hands each record to the
/// Core normalizer as a typed <see cref="CardTransactionRecord"/>. In production an HTTP adapter would read the API
/// response stream the same way.
/// </summary>
public sealed class CardProcessorAdapter(IOptions<CardProcessorOptions> options, IRecordNormalizer<CardTransactionRecord> normalizer) : ITransactionSource
{
    private const string FormatError = "Record does not match the card transaction format.";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public string SourceSystem => SourceSystems.CardProcessor;

    /// <summary>Streams the array. A missing file, or one that is not a JSON array, stops the run; the file is checked only when this source is read.</summary>
    public async IAsyncEnumerable<RecordResult> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var filePath = FilePaths.RequireExisting(options.Value.FilePath);
        await using var stream = File.OpenRead(filePath);
        await foreach (var element in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream, cancellationToken: cancellationToken))
        {
            yield return Read(element);
        }
    }

    /// <summary>Maps one element to the Core input model and normalizes it.</summary>
    internal RecordResult Read(JsonElement element) => normalizer.Normalize(Parse(element));

    private SourceRecord<CardTransactionRecord> Parse(JsonElement element)
    {
        var raw = element.GetRawText();
        var dto = ReadDto(element);
        if (dto is null)
        {
            return SourceRecord<CardTransactionRecord>.Unreadable(TransactionIdOf(element), FormatError, raw);
        }

        var record = new CardTransactionRecord(
            TransactionRef: dto.TransactionId,
            CustomerRef: dto.Account?.CustomerRef,
            FirstName: dto.Account?.Holder?.FirstName,
            LastName: dto.Account?.Holder?.LastName,
            HolderContent: HolderText(element),
            PostedAt: dto.PostedAt,
            Amount: dto.Amount?.Value is { } value ? AmountValue(value) : null,
            Currency: dto.Amount?.Currency,
            Direction: dto.Amount?.Direction,
            MerchantName: dto.Merchant?.Name,
            MerchantMcc: dto.Merchant?.Mcc);
        return SourceRecord<CardTransactionRecord>.Read(record, raw);
    }

    /// <summary>
    /// The JSON serializer reports a shape mismatch only by throwing; that is caught here, at the parsing boundary,
    /// and the record becomes unreadable.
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

    private static CardAmountValue AmountValue(JsonElement value) => new(
        Number: value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : null,
        Text: value.ValueKind == JsonValueKind.String ? value.GetString() : null,
        Content: value.GetRawText());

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

    // The card processor API response, as the provider's DTOs.
    private sealed record CardTransactionDto(string? TransactionId, AccountDto? Account, string? PostedAt, AmountDto? Amount, MerchantDto? Merchant);

    private sealed record AccountDto(string? CustomerRef, string? CountryCode, HolderDto? Holder);

    private sealed record HolderDto(string? FirstName, string? LastName);

    private sealed record AmountDto(JsonElement? Value, string? Currency, string? Direction);

    private sealed record MerchantDto(string? Name, string? Mcc);
}

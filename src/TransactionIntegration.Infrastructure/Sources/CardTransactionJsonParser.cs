using System.Text.Json;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Infrastructure.Sources;

/// <summary>
/// The Source B API format: one element of the response array, deserialized into the provider's DTOs and mapped to
/// <see cref="CardTransactionRecord"/>. A record whose shape does not match the DTOs is unreadable.
/// </summary>
public sealed class CardTransactionJsonParser
{
    private const string FormatError = "Record does not match the card transaction format.";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public SourceRecord<CardTransactionRecord> Parse(JsonElement element)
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

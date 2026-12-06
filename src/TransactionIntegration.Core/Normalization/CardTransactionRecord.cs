namespace TransactionIntegration.Core.Normalization;

/// <summary>One Source B record as delivered. Country code is not part of the target model.</summary>
public sealed record CardTransactionRecord(
    string? TransactionRef,
    string? CustomerRef,
    string? FirstName,
    string? LastName,
    string? HolderContent,
    string? PostedAt,
    CardAmountValue? Amount,
    string? Currency,
    string? Direction,
    string? MerchantName,
    string? MerchantMcc);

/// <summary>
/// The amount as delivered: a number, a string, or neither. <see cref="Content"/> is the value exactly as received,
/// kept as the original value of an amount rejection.
/// </summary>
public sealed record CardAmountValue(decimal? Number, string? Text, string Content);

namespace TransactionIntegration.Core.Normalization;

/// <summary>One Source A record, field by field as delivered. Branch is not part of the target model.</summary>
public sealed record CoreBankingRecord(
    string TransactionRef,
    string CustomerRef,
    string CustomerName,
    string Date,
    string Amount,
    string Currency,
    string TransactionCode,
    string Description);

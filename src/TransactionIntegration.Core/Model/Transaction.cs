namespace TransactionIntegration.Core.Model;

public static class SourceSystems
{
    public const string CoreBanking = "CORE_BANKING";
    public const string CardProcessor = "CARD_PROCESSOR";
}

public enum Direction
{
    Debit,
    Credit,
}

/// <summary>A transaction after all business rules were applied, ready to be stored.</summary>
public sealed record NormalizedTransaction(
    string SourceSystem,
    string TransactionRef,
    string CustomerRef,
    string CustomerFullName,
    DateTimeOffset TransactionTimestamp,
    DateOnly BusinessDate,
    Direction Direction,
    decimal OriginalAmount,
    string Currency,
    decimal IlsAmount,
    string Category,
    string? Description,
    bool RequiresReview);

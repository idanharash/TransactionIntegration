namespace TransactionIntegration.Infrastructure.Sources;

public sealed class CoreBankingOptions
{
    /// <summary>The core banking extract; relative to the current directory.</summary>
    public string FilePath { get; set; } = "";
}

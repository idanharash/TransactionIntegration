namespace TransactionIntegration.Infrastructure.Sources;

public sealed class CardProcessorOptions
{
    /// <summary>The saved card processor API response; relative to the current directory.</summary>
    public string FilePath { get; set; } = "";
}

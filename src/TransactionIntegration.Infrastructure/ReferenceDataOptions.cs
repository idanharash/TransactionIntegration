namespace TransactionIntegration.Infrastructure;

public sealed class ReferenceDataOptions
{
    /// <summary>The reference data file; relative to the current directory.</summary>
    public string FilePath { get; set; } = "";
}

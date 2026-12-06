namespace TransactionIntegration.Console;

/// <summary>Strongly typed settings from appsettings.json. Relative paths resolve against the current directory.</summary>
public sealed class AppSettings
{
    public string DatabasePath { get; init; } = "";
    public string CoreBankingPath { get; init; } = "";
    public string CardProcessorPath { get; init; } = "";
    public string ReferenceDataPath { get; init; } = "";
    public string AnalyticsSqlPath { get; init; } = "";
    public int BatchSize { get; init; }
    public int MaxAttempts { get; init; }
    public int RetryDelayMilliseconds { get; init; }

    public void Validate()
    {
        Require(DatabasePath, nameof(DatabasePath));
        Require(CoreBankingPath, nameof(CoreBankingPath));
        Require(CardProcessorPath, nameof(CardProcessorPath));
        Require(ReferenceDataPath, nameof(ReferenceDataPath));
        Require(AnalyticsSqlPath, nameof(AnalyticsSqlPath));
        if (BatchSize <= 0)
        {
            throw new InvalidOperationException($"Setting {nameof(BatchSize)} must be a positive number.");
        }

        if (MaxAttempts <= 0 || RetryDelayMilliseconds < 0)
        {
            throw new InvalidOperationException($"Settings {nameof(MaxAttempts)} (positive) and {nameof(RetryDelayMilliseconds)} (not negative) are invalid.");
        }
    }

    private static void Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Setting {name} is missing.");
        }
    }
}

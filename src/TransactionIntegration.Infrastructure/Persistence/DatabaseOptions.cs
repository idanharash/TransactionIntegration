namespace TransactionIntegration.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    /// <summary>The SQLite database file; relative to the current directory, created if missing.</summary>
    public string FilePath { get; set; } = "";

    /// <summary>How long SQLite itself waits for a lock before reporting the database as busy.</summary>
    public int BusyTimeoutSeconds { get; set; } = 30;
}

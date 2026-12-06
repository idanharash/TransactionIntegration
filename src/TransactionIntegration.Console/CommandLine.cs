namespace TransactionIntegration.Console;

/// <summary>A parsed command: ingest the given source keys in order, or run the analytics.</summary>
public sealed record Command(bool Analytics, IReadOnlyList<string> SourceKeys);

/// <summary>Parses the command line. Source keys match the keyed <c>ITransactionSource</c> registrations.</summary>
public sealed class CommandLineParser
{
    public const string Usage = """
        Usage (from the repository root):
          dotnet run --project src/TransactionIntegration.Console -- --source A|B|all
          dotnet run --project src/TransactionIntegration.Console -- --analytics
        """;

    /// <summary>The command, or null when the arguments are not valid.</summary>
    public Command? Parse(IReadOnlyList<string> args) => args switch
    {
        ["--analytics"] => new Command(Analytics: true, SourceKeys: []),
        ["--source", var source] => source.ToUpperInvariant() switch
        {
            "A" => new Command(Analytics: false, SourceKeys: ["A"]),
            "B" => new Command(Analytics: false, SourceKeys: ["B"]),
            "ALL" => new Command(Analytics: false, SourceKeys: ["A", "B"]),
            _ => null,
        },
        _ => null,
    };
}

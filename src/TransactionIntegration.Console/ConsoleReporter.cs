using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Infrastructure.Persistence;

namespace TransactionIntegration.Console;

/// <summary>Everything the application writes to the console for the user (logs go through ILogger).</summary>
public sealed class ConsoleReporter
{
    public void Usage() => System.Console.Error.WriteLine(CommandLineParser.Usage);

    public void Failure(Exception exception) =>
        System.Console.Error.WriteLine($"FAILED: {exception.GetType().Name}: {exception.Message}");

    public void Cancelled() =>
        System.Console.Error.WriteLine("CANCELLED: committed batches are kept; re-running the source is safe.");

    public void Summary(IngestionSummary s)
    {
        System.Console.WriteLine();
        System.Console.WriteLine($"Ingestion summary: {s.SourceSystem}");
        System.Console.WriteLine($"  Received records:      {s.Received}");
        System.Console.WriteLine($"  Inserted transactions: {s.Inserted}");
        System.Console.WriteLine($"  Duplicates:            {s.Duplicates}");
        System.Console.WriteLine($"  Rejected records:      {s.Rejected}");
        System.Console.WriteLine($"  Corrected records:     {s.Corrected}");
        System.Console.WriteLine($"  Potential duplicates:  {s.PotentialDuplicates}");
    }

    public void Table(QueryResult result)
    {
        System.Console.WriteLine();
        System.Console.WriteLine(result.Title);
        var widths = result.Columns.Select((column, i) => result.Rows.Select(row => row[i].Length).Append(column.Length).Max()).ToList();
        string Line(IReadOnlyList<string> cells) => "| " + string.Join(" | ", cells.Select((cell, i) => cell.PadRight(widths[i]))) + " |";
        System.Console.WriteLine(Line(result.Columns));
        System.Console.WriteLine("|" + string.Join("|", widths.Select(w => new string('-', w + 2))) + "|");
        foreach (var row in result.Rows)
        {
            System.Console.WriteLine(Line(row));
        }

        if (result.Rows.Count == 0)
        {
            System.Console.WriteLine("(no rows)");
        }
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TransactionIntegration.Console;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;
using TransactionIntegration.Infrastructure;
using TransactionIntegration.Infrastructure.Persistence;
using TransactionIntegration.Infrastructure.Sources;

const string Usage = """
    Usage (from the repository root):
      dotnet run --project src/TransactionIntegration.Console -- --source A|B|all
      dotnet run --project src/TransactionIntegration.Console -- --analytics
    """;

var analytics = args is ["--analytics"];

string[]? sources = args is ["--source", var sourceArg] ? sourceArg.ToUpperInvariant() switch
{
    "A" => ["A"],
    "B" => ["B"],
    "ALL" => ["A", "B"],
    _ => null,
} : null;

if (sources is null && !analytics)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();
    var settings = configuration.GetSection("App").Get<AppSettings>() ?? throw new InvalidOperationException("Settings section App is missing.");
    settings.Validate();

    var services = new ServiceCollection()
        .AddLogging(logging => logging
            .AddConfiguration(configuration.GetSection("Logging"))
            .AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "HH:mm:ss "; }))
        .AddSingleton(settings)
        .Configure<ReferenceDataOptions>(o => o.FilePath = settings.ReferenceDataPath)
        .Configure<CoreBankingOptions>(o => o.FilePath = settings.CoreBankingPath)
        .Configure<CardProcessorOptions>(o => o.FilePath = settings.CardProcessorPath)
        .Configure<DatabaseOptions>(o => o.FilePath = settings.DatabasePath)
        .Configure<IngestionOptions>(o => o.BatchSize = settings.BatchSize)
        .Configure<RetryOptions>(o => { o.MaxAttempts = settings.MaxAttempts; o.Delay = TimeSpan.FromMilliseconds(settings.RetryDelayMilliseconds); })
        .AddSingleton(TimeProvider.System)
        .AddSingleton<ReferenceDataLoader>()
        .AddSingleton(provider => provider.GetRequiredService<ReferenceDataLoader>().Load())
        .AddSingleton<SqliteDatabase>()
        .AddSingleton<ITransactionStore, SqliteTransactionStore>()
        .AddSingleton<IIngestionService, IngestionService>()
        .AddSingleton<AnalyticsRunner>()
        .AddSingleton<ITransactionRules, TransactionRules>()
        .AddSingleton<IRecordNormalizer<CoreBankingRecord>, CoreBankingNormalizer>()
        .AddSingleton<IRecordNormalizer<CardTransactionRecord>, CardProcessorNormalizer>()
        .AddKeyedSingleton<ITransactionSource, CoreBankingAdapter>("A")
        .AddKeyedSingleton<ITransactionSource, CardProcessorAdapter>("B")
        .BuildServiceProvider();

    using (services)
    {
        var cancellationToken = CancellationToken.None;
        await services.GetRequiredService<SqliteDatabase>().InitializeAsync(cancellationToken);
        if (analytics)
        {
            var sql = await File.ReadAllTextAsync(FilePaths.RequireExisting(settings.AnalyticsSqlPath), cancellationToken);
            foreach (var result in await services.GetRequiredService<AnalyticsRunner>().RunAsync(sql, cancellationToken))
            {
                PrintTable(result);
            }

            return 0;
        }

        foreach (var name in sources!)
        {
            var source = services.GetRequiredKeyedService<ITransactionSource>(name);
            var summary = await services.GetRequiredService<IIngestionService>().IngestAsync(source, cancellationToken);
            PrintSummary(summary);
        }
    }

    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FAILED: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

static void PrintTable(QueryResult result)
{
    Console.WriteLine();
    Console.WriteLine(result.Title);
    var widths = result.Columns.Select((column, i) => result.Rows.Select(row => row[i].Length).Append(column.Length).Max()).ToList();
    string Line(IReadOnlyList<string> cells) => "| " + string.Join(" | ", cells.Select((cell, i) => cell.PadRight(widths[i]))) + " |";
    Console.WriteLine(Line(result.Columns));
    Console.WriteLine("|" + string.Join("|", widths.Select(w => new string('-', w + 2))) + "|");
    foreach (var row in result.Rows)
    {
        Console.WriteLine(Line(row));
    }

    if (result.Rows.Count == 0)
    {
        Console.WriteLine("(no rows)");
    }
}

static void PrintSummary(IngestionSummary s)
{
    Console.WriteLine();
    Console.WriteLine($"Ingestion summary: {s.SourceSystem}");
    Console.WriteLine($"  Received records:      {s.Received}");
    Console.WriteLine($"  Inserted transactions: {s.Inserted}");
    Console.WriteLine($"  Duplicates:            {s.Duplicates}");
    Console.WriteLine($"  Rejected records:      {s.Rejected}");
    Console.WriteLine($"  Corrected records:     {s.Corrected}");
    Console.WriteLine($"  Potential duplicates:  {s.PotentialDuplicates}");
}

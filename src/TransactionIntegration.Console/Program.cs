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
        .AddSingleton(TimeProvider.System)
        .AddSingleton(_ => new ReferenceDataLoader(ExistingFile(settings.ReferenceDataPath)))
        .AddSingleton(provider => provider.GetRequiredService<ReferenceDataLoader>().Load())
        .AddSingleton(new IngestionOptions { BatchSize = settings.BatchSize })
        .AddSingleton(new RetryOptions { MaxAttempts = settings.MaxAttempts, Delay = TimeSpan.FromMilliseconds(settings.RetryDelayMilliseconds) })
        .AddSingleton(new SqliteDatabase(Path.GetFullPath(settings.DatabasePath)))
        .AddSingleton<ITransactionStore, SqliteTransactionStore>()
        .AddSingleton<IIngestionService, IngestionService>()
        .AddSingleton<AnalyticsRunner>()
        .AddSingleton<ITransactionRules, TransactionRules>()
        .AddSingleton<IRecordNormalizer<CoreBankingRecord>, CoreBankingNormalizer>()
        .AddSingleton<IRecordNormalizer<CardTransactionRecord>, CardProcessorNormalizer>()
        .AddSingleton<CoreBankingLineParser>()
        .AddSingleton<CardTransactionJsonParser>()
        .AddKeyedSingleton<ITransactionSource>("A", (provider, _) => new CoreBankingCsvSource(ExistingFile(settings.CoreBankingPath),
            provider.GetRequiredService<CoreBankingLineParser>(), provider.GetRequiredService<IRecordNormalizer<CoreBankingRecord>>()))
        .AddKeyedSingleton<ITransactionSource>("B", (provider, _) => new CardProcessorJsonSource(ExistingFile(settings.CardProcessorPath),
            provider.GetRequiredService<CardTransactionJsonParser>(), provider.GetRequiredService<IRecordNormalizer<CardTransactionRecord>>()))
        .BuildServiceProvider();

    using (services)
    {
        var cancellationToken = CancellationToken.None;
        await services.GetRequiredService<SqliteDatabase>().InitializeAsync(cancellationToken);
        if (analytics)
        {
            var sql = await File.ReadAllTextAsync(ExistingFile(settings.AnalyticsSqlPath), cancellationToken);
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

static string ExistingFile(string path)
{
    var fullPath = Path.GetFullPath(path);
    return File.Exists(fullPath)
        ? fullPath
        : throw new FileNotFoundException($"File not found: {fullPath}. Run the commands from the repository root.");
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

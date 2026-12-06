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
      dotnet run --project src/TransactionIntegration.Console -- --source A
    """;

if (args is not ["--source", var sourceArg] || !string.Equals(sourceArg, "A", StringComparison.OrdinalIgnoreCase))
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
        .AddSingleton(_ => ReferenceDataLoader.Load(ExistingFile(settings.ReferenceDataPath)))
        .AddSingleton(new IngestionOptions { BatchSize = settings.BatchSize })
        .AddSingleton(new SqliteDatabase(Path.GetFullPath(settings.DatabasePath)))
        .AddSingleton<ITransactionStore, SqliteTransactionStore>()
        .AddSingleton<IngestionService>()
        .AddSingleton<CoreBankingNormalizer>()
        .BuildServiceProvider();

    using (services)
    {
        var cancellationToken = CancellationToken.None;
        await services.GetRequiredService<SqliteDatabase>().InitializeAsync(cancellationToken);
        var source = new CoreBankingCsvSource(ExistingFile(settings.CoreBankingPath), services.GetRequiredService<CoreBankingNormalizer>());
        var summary = await services.GetRequiredService<IngestionService>().IngestAsync(source, cancellationToken);
        PrintSummary(summary);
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

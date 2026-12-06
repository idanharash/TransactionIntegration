using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Infrastructure;
using TransactionIntegration.Infrastructure.Persistence;

namespace TransactionIntegration.Console;

/// <summary>
/// Runs one command: ingestion of the selected sources in order, or the analytics. Returns the process exit code:
/// 0 success, 1 failure or cancellation, 2 invalid arguments.
/// </summary>
public sealed class ApplicationRunner(
    CommandLineParser parser,
    ConsoleReporter reporter,
    SqliteDatabase database,
    IIngestionService ingestion,
    AnalyticsRunner analytics,
    IOptions<AnalyticsOptions> analyticsOptions,
    IServiceProvider services)
{
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        if (parser.Parse(args) is not { } command)
        {
            reporter.Usage();
            return 2;
        }

        try
        {
            await database.InitializeAsync(cancellationToken);
            if (command.Analytics)
            {
                await RunAnalyticsAsync(cancellationToken);
            }
            else
            {
                await IngestAsync(command.SourceKeys, cancellationToken);
            }

            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reporter.Cancelled();
            return 1;
        }
        catch (Exception exception)
        {
            reporter.Failure(exception);
            return 1;
        }
    }

    private async Task RunAnalyticsAsync(CancellationToken cancellationToken)
    {
        var sql = await File.ReadAllTextAsync(FilePaths.RequireExisting(analyticsOptions.Value.SqlFilePath), cancellationToken);
        foreach (var result in await analytics.RunAsync(sql, cancellationToken))
        {
            reporter.Table(result);
        }
    }

    private async Task IngestAsync(IReadOnlyList<string> sourceKeys, CancellationToken cancellationToken)
    {
        foreach (var key in sourceKeys)
        {
            // The key comes from the command line, so the keyed source is resolved here, when it is needed.
            var source = services.GetRequiredKeyedService<ITransactionSource>(key);
            reporter.Summary(await ingestion.IngestAsync(source, cancellationToken));
        }
    }
}

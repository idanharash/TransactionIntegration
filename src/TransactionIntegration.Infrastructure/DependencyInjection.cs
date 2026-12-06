using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Infrastructure.Persistence;
using TransactionIntegration.Infrastructure.Sources;

namespace TransactionIntegration.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Source adapters, reference data, SQLite persistence and analytics, with their validated options.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        AddFileOptions<DatabaseOptions>(services, configuration, "Database", o => o.FilePath);
        AddFileOptions<ReferenceDataOptions>(services, configuration, "ReferenceData", o => o.FilePath);
        AddFileOptions<CoreBankingOptions>(services, configuration, "Sources:CoreBanking", o => o.FilePath);
        AddFileOptions<CardProcessorOptions>(services, configuration, "Sources:CardProcessor", o => o.FilePath);
        services.AddOptions<RetryOptions>()
            .Bind(configuration.GetSection("Retry"))
            .Validate(o => o.MaxAttempts > 0 && o.Delay >= TimeSpan.Zero, "Settings Retry:MaxAttempts (positive) and Retry:Delay (not negative) are invalid.")
            .ValidateOnStart();

        return services
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ReferenceDataLoader>()
            .AddSingleton(provider => provider.GetRequiredService<ReferenceDataLoader>().Load())
            .AddSingleton<SqliteDatabase>()
            .AddSingleton<ITransactionStore, SqliteTransactionStore>()
            .AddSingleton<AnalyticsRunner>()
            .AddKeyedSingleton<ITransactionSource, CoreBankingAdapter>("A")
            .AddKeyedSingleton<ITransactionSource, CardProcessorAdapter>("B");
    }

    /// <summary>Binds a section whose file path is required; whether the file exists is checked only when it is used.</summary>
    private static void AddFileOptions<TOptions>(IServiceCollection services, IConfiguration configuration, string section, Func<TOptions, string> filePath)
        where TOptions : class =>
        services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(section))
            .Validate(o => !string.IsNullOrWhiteSpace(filePath(o)), $"Setting {section}:FilePath is missing.")
            .ValidateOnStart();
}

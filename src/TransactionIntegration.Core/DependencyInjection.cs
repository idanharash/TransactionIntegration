using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TransactionIntegration.Core.Ingestion;
using TransactionIntegration.Core.Model;
using TransactionIntegration.Core.Normalization;

namespace TransactionIntegration.Core;

public static class DependencyInjection
{
    /// <summary>Business rules, normalizers and the ingestion service, with their validated options.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IngestionOptions>()
            .Bind(configuration.GetSection("Ingestion"))
            .Validate(o => o.BatchSize > 0, "Setting Ingestion:BatchSize must be a positive number.")
            .ValidateOnStart();

        return services
            .AddSingleton<ITransactionRules, TransactionRules>()
            .AddSingleton<IRecordNormalizer<CoreBankingRecord>, CoreBankingNormalizer>()
            .AddSingleton<IRecordNormalizer<CardTransactionRecord>, CardProcessorNormalizer>()
            .AddSingleton<IIngestionService, IngestionService>();
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace TransactionIntegration.Console;

public static class DependencyInjection
{
    /// <summary>The console layer: argument parsing, output and the runner that orchestrates a command.</summary>
    public static IServiceCollection AddConsoleApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AnalyticsOptions>()
            .Bind(configuration.GetSection("Analytics"))
            .Validate(o => !string.IsNullOrWhiteSpace(o.SqlFilePath), "Setting Analytics:SqlFilePath is missing.")
            .ValidateOnStart();

        return services
            .AddSingleton<CommandLineParser>()
            .AddSingleton<ConsoleReporter>()
            .AddSingleton<ApplicationRunner>();
    }
}

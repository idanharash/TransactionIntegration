using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TransactionIntegration.Console;
using TransactionIntegration.Core;
using TransactionIntegration.Infrastructure;

// Composition root: configuration, logging and registrations; the work is done by ApplicationRunner.
try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .Build();

    await using var services = new ServiceCollection()
        .AddLogging(logging => logging
            .AddConfiguration(configuration.GetSection("Logging"))
            .AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "HH:mm:ss "; }))
        .AddApplication(configuration)
        .AddInfrastructure(configuration)
        .AddConsoleApplication(configuration)
        .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    services.GetRequiredService<IStartupValidator>().Validate(); // all settings, before any work

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
    return await services.GetRequiredService<ApplicationRunner>().RunAsync(args, cancellation.Token);
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FAILED: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

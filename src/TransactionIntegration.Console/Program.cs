using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TransactionIntegration.Console;
using TransactionIntegration.Core;
using TransactionIntegration.Infrastructure;

// Composition root: the Generic Host supplies configuration (appsettings.json next to the executable), logging,
// options validation and Ctrl+C handling; the work is done by ApplicationRunner.
try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Logging.ClearProviders().AddSimpleConsole(options => { options.SingleLine = true; options.TimestampFormat = "HH:mm:ss "; });
    builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
    builder.Services
        .AddApplication(builder.Configuration)
        .AddInfrastructure(builder.Configuration)
        .AddConsoleApplication(builder.Configuration);

    using var host = builder.Build();
    await host.StartAsync(); // validates all settings before any work
    var stopping = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping; // cancelled by Ctrl+C
    var exitCode = await host.Services.GetRequiredService<ApplicationRunner>().RunAsync(args, stopping);
    await host.StopAsync();
    return exitCode;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"FAILED: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

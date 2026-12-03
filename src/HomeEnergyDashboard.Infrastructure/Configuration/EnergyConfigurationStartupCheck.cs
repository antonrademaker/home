using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Configuration;

public sealed class EnergyConfigurationStartupCheck(
    EnergyRuntimeConfiguration configuration,
    ILogger<EnergyConfigurationStartupCheck> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var options = configuration.Read();
        var error = configuration.ValidateStartup(options);
        if (error is not null)
        {
            logger.LogCritical("Invalid energy runtime configuration: {ConfigurationError}", error);
            throw new InvalidOperationException(error);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

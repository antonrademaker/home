using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class EnergyPollingService(
    IEnergyDataSource source,
    DashboardCache cache,
    EnergyRuntimeConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<EnergyPollingService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enum.GetValues<EnergyArea>().Select(area => PollAreaAsync(area, stoppingToken)));

    private async Task PollAreaAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var options = configuration.Read();
            var startupError = configuration.ValidateStartup(options);
            var areaError = startupError is null ? configuration.ValidateArea(options, area) : "invalid-runtime-configuration";
            var delay = TimeSpan.FromSeconds(30);

            if (areaError is not null)
            {
                cache.SetFailure(area, areaError);
                logger.LogWarning("Energy area {Area} configuration is invalid ({DiagnosticCode}).", area, areaError);
            }
            else
            {
                delay = configuration.GetPollingInterval(options, area);
                try
                {
                    var data = await source.ReadAreaAsync(area, cancellationToken);
                    cache.SetSuccess(area, data, timeProvider.GetUtcNow());
                }
                catch (EnergyDataUnavailableException exception)
                {
                    cache.SetFailure(area, exception.DiagnosticCode);
                    logger.LogWarning(
                        "Energy area {Area} is unavailable ({DiagnosticCode}).",
                        area,
                        exception.DiagnosticCode);
                }
                catch (HttpRequestException)
                {
                    cache.SetFailure(area, "upstream-request-failed");
                    logger.LogWarning("Energy area {Area} request failed.", area);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    cache.SetFailure(area, "upstream-request-timeout");
                    logger.LogWarning("Energy area {Area} request timed out.", area);
                }
            }

            try
            {
                await Task.Delay(delay, timeProvider, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}

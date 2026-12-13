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
    ILogger<EnergyPollingService> logger,
    EnergyTelemetry? telemetry = null) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enum.GetValues<EnergyArea>().Select(area => PollAreaAsync(area, stoppingToken)));

    private async Task PollAreaAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = await PollOnceAsync(area, cancellationToken);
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

    private async Task<TimeSpan> PollOnceAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        var startedAt = telemetry is null ? 0 : timeProvider.GetTimestamp();
        using var span = telemetry is null ? null : EnergyTelemetry.StartPoll(area);
        var options = configuration.Read();
        var startupError = configuration.ValidateStartup(options);
        var areaError = startupError is null ? configuration.ValidateArea(options, area) : "invalid-runtime-configuration";
        if (areaError is not null)
        {
            cache.SetFailure(area, areaError);
            logger.LogWarning("Energy area {Area} configuration is invalid ({DiagnosticCode}).", area, areaError);
            telemetry?.RecordPoll(span, area, PollOutcome.InvalidConfiguration, startedAt);
            return TimeSpan.FromSeconds(30);
        }

        var delay = configuration.GetPollingInterval(options, area);
        var outcome = PollOutcome.Success;
        try
        {
            var data = await source.ReadAreaAsync(area, cancellationToken);
            cache.SetSuccess(area, data, timeProvider.GetUtcNow());
        }
        catch (EnergyDataUnavailableException exception)
        {
            outcome = PollOutcome.Failure;
            cache.SetFailure(area, exception.DiagnosticCode);
            logger.LogWarning("Energy area {Area} is unavailable ({DiagnosticCode}).", area, exception.DiagnosticCode);
        }
        catch (HttpRequestException)
        {
            outcome = PollOutcome.Failure;
            cache.SetFailure(area, "upstream-request-failed");
            logger.LogWarning("Energy area {Area} request failed.", area);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            outcome = PollOutcome.Timeout;
            cache.SetFailure(area, "upstream-request-timeout");
            logger.LogWarning("Energy area {Area} request timed out.", area);
        }

        telemetry?.RecordPoll(span, area, outcome, startedAt);
        return delay;
    }
}

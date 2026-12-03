using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;

namespace HomeEnergyDashboard.Infrastructure.Data;

public sealed class ConfiguredEnergyDataSource(
    EnergyRuntimeConfiguration configuration,
    SyntheticEnergyDataSource syntheticSource,
    HomeAssistantEnergyDataSource homeAssistantSource) : IEnergyDataSource
{
    public Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken)
    {
        var options = configuration.Read();
        var startupError = configuration.ValidateStartup(options);
        if (startupError is not null)
        {
            throw new EnergyDataUnavailableException("invalid-runtime-configuration");
        }

        var areaError = configuration.ValidateArea(options, area);
        if (areaError is not null)
        {
            throw new EnergyDataUnavailableException(areaError);
        }

        return string.Equals(options.Mode, "Synthetic", StringComparison.OrdinalIgnoreCase)
            ? syntheticSource.ReadAreaAsync(area, cancellationToken)
            : homeAssistantSource.ReadAreaAsync(area, cancellationToken);
    }
}

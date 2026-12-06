using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeEnergyDashboard.Tests;

public sealed class EnergyPollingServiceTests
{
    [Fact]
    public async Task Failed_price_poll_does_not_suppress_other_areas()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var configuration = new EnergyRuntimeConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "Synthetic",
                ["Energy:Scenario"] = "Normal",
                ["Energy:Polling:PricesSeconds"] = "3600",
                ["Energy:Polling:SolarSeconds"] = "3600",
                ["Energy:Polling:GridSeconds"] = "3600",
                ["Energy:Polling:VehicleSeconds"] = "3600"
            })
            .Build());
        var cache = new DashboardCache();
        var source = new PartialFailureSource(now);
        var poller = new EnergyPollingService(
            source,
            cache,
            configuration,
            new FixedTimeProvider(now),
            NullLogger<EnergyPollingService>.Instance);

        var cancellationToken = TestContext.Current.CancellationToken;
        await poller.StartAsync(cancellationToken);
        await source.AllAreasRequested.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await poller.StopAsync(cancellationToken);
        var snapshot = cache.GetSnapshot();

        Assert.Equal(AreaAvailability.Unavailable, snapshot.Prices.Availability);
        Assert.Equal("price-source-unavailable", snapshot.Prices.DiagnosticCode);
        Assert.Equal(AreaAvailability.Available, snapshot.Solar.Availability);
        Assert.Equal(AreaAvailability.Available, snapshot.Grid.Availability);
        Assert.Equal(AreaAvailability.Available, snapshot.Vehicle.Availability);
        Assert.Equal(now, snapshot.Solar.RetrievedAtUtc);
        Assert.Equal(0m, snapshot.Grid.Data?.ImportPower.Value);
    }

    private sealed class PartialFailureSource(DateTimeOffset now) : IEnergyDataSource
    {
        private readonly TaskCompletionSource _allAreasRequested = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestedAreaCount;

        public Task AllAreasRequested => _allAreasRequested.Task;

        public Task<EnergyAreaData> ReadAreaAsync(EnergyArea area, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requestedAreaCount) == Enum.GetValues<EnergyArea>().Length)
            {
                _allAreasRequested.TrySetResult();
            }

            return area switch
            {
                EnergyArea.Prices => Task.FromException<EnergyAreaData>(
                    new EnergyDataUnavailableException("price-source-unavailable")),
                EnergyArea.Solar => Task.FromResult<EnergyAreaData>(new SolarAreaData(
                    Measurement(EnergyRole.SolarProductionPower, 800m, MeasurementUnit.Watt),
                    [])),
                EnergyArea.Grid => Task.FromResult<EnergyAreaData>(new GridAreaData(
                    Measurement(EnergyRole.GridImportPower, 0m, MeasurementUnit.Watt),
                    Measurement(EnergyRole.GridExportPower, 0m, MeasurementUnit.Watt))),
                EnergyArea.Vehicle => Task.FromResult<EnergyAreaData>(new VehicleAreaData(
                    Measurement(EnergyRole.VehicleChargingPower, 0m, MeasurementUnit.Watt),
                    Measurement(EnergyRole.VehicleBatteryPercentage, 80m, MeasurementUnit.Percent))),
                EnergyArea.Weather => Task.FromResult<EnergyAreaData>(new WeatherAreaData(
                    Measurement(EnergyRole.OutsideTemperature, 10m, MeasurementUnit.Celsius),
                    Measurement(EnergyRole.RainRate, 0m, MeasurementUnit.MillimetersPerHour),
                    Measurement(EnergyRole.OpenWindowsForCooling, 0m, MeasurementUnit.State))),
                _ => throw new ArgumentOutOfRangeException(nameof(area), area, "Unknown energy area.")
            };
        }

        private Measurement Measurement(EnergyRole role, decimal value, MeasurementUnit unit) =>
            new(role, value, unit, MeasurementAvailability.Available, "Synthetic", now, now);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

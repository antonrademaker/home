using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Configuration;
using HomeEnergyDashboard.Infrastructure.Data;
using Microsoft.Extensions.Configuration;

namespace HomeEnergyDashboard.Tests;

public sealed class SyntheticEnergyDataSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task Normal_scenario_returns_each_area_with_normalized_units()
    {
        var source = CreateSource("Normal");

        var solar = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.Equal(1850m, solar.ProductionPower.Value);
        Assert.Equal(MeasurementUnit.Watt, solar.ProductionPower.Unit);
        Assert.Equal(0m, grid.ImportPower.Value);
        Assert.Equal(MeasurementAvailability.Available, grid.ImportPower.Availability);
        Assert.Equal(60, solar.PowerHistory.Count);
        Assert.Equal(new PowerSample(Now, 1850m), solar.PowerHistory[^1]);
        Assert.Equal(Enumerable.Range(0, 60).Select(index => new PowerSample(Now.AddMinutes(index - 59), 0m)),
            grid.NetPowerHistory);
    }

    [Fact]
    public async Task Negative_price_scenario_preserves_negative_values_and_interval_boundaries()
    {
        var source = CreateSource("NegativePrices");

        var prices = (PriceAreaData)await source.ReadAreaAsync(EnergyArea.Prices, CancellationToken.None);

        Assert.Contains(prices.Intervals, interval => interval.ValuePerKilowattHour < 0);
        Assert.All(prices.Intervals, interval => Assert.True(interval.EndUtc > interval.StartUtc));
    }

    [Fact]
    public async Task Missing_scenario_keeps_unavailable_values_distinct_from_zero()
    {
        var source = CreateSource("Missing");

        var solar = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);
        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);
        var prices = (PriceAreaData)await source.ReadAreaAsync(EnergyArea.Prices, CancellationToken.None);

        Assert.Null(grid.ImportPower.Value);
        Assert.Equal(MeasurementAvailability.Unavailable, grid.ImportPower.Availability);
        Assert.Equal(0m, grid.ExportPower.Value);
        Assert.Equal(MeasurementAvailability.Unavailable, solar.ProductionPower.Availability);
        Assert.Equal(60, solar.PowerHistory.Count);
        Assert.All(solar.PowerHistory, sample => Assert.Equal(0m, sample.Watts));
        Assert.Contains(prices.Intervals, interval =>
            interval.Availability == MeasurementAvailability.Unavailable &&
            interval.ValuePerKilowattHour is null);
    }

    [Fact]
    public async Task Stale_scenario_keeps_retrieval_time_separate_from_source_time()
    {
        var source = CreateSource("Stale");

        var solar = (SolarAreaData)await source.ReadAreaAsync(EnergyArea.Solar, CancellationToken.None);

        Assert.Equal(MeasurementAvailability.Stale, solar.ProductionPower.Availability);
        Assert.Equal(Now.AddMinutes(-30), solar.ProductionPower.RetrievedAtUtc);
        Assert.Equal(Now.AddMinutes(-30), solar.ProductionPower.SourceTimestampUtc);
        Assert.Equal(new PowerSample(Now.AddMinutes(-30), 1850m), solar.PowerHistory[^31]);
        Assert.Equal(new PowerSample(Now.AddMinutes(-29), 0m), solar.PowerHistory[^30]);
        Assert.Equal(new PowerSample(Now, 0m), solar.PowerHistory[^1]);
    }

    [Fact]
    public async Task Exporting_scenario_supplies_grid_power_and_distinct_applicable_tariffs()
    {
        var source = CreateSource("Exporting");

        var grid = (GridAreaData)await source.ReadAreaAsync(EnergyArea.Grid, CancellationToken.None);

        Assert.True(grid.ExportPower.Value > grid.ImportPower.Value);
        Assert.Contains(grid.NetPowerHistory, sample => sample.Watts > 0);
        Assert.Contains(grid.NetPowerHistory, sample => sample.Watts < 0);
        Assert.Contains(grid.ExportCompensation, interval => interval.EurosPerKilowattHour > 0);
        Assert.Contains(grid.ExportCompensation, interval => interval.EurosPerKilowattHour == 0);
        Assert.Equal(-0.02m,
            Assert.Single(grid.ExportCompensation.Where(interval => interval.StartUtc <= Now && Now < interval.EndUtc))
                .EurosPerKilowattHour);
    }

    [Fact]
    public async Task Charging_scenario_supplies_vehicle_readings()
    {
        var source = CreateSource("Charging");

        var vehicle = (VehicleAreaData)await source.ReadAreaAsync(EnergyArea.Vehicle, CancellationToken.None);

        Assert.Equal(3600m, vehicle.ChargingPower.Value);
        Assert.Equal(62m, vehicle.BatteryPercentage.Value);
    }

    [Fact]
    public async Task Outage_scenario_reports_unavailability_without_home_assistant_access()
    {
        var source = CreateSource("Outage");

        var error = await Assert.ThrowsAsync<EnergyDataUnavailableException>(
            () => source.ReadAreaAsync(EnergyArea.Prices, CancellationToken.None));

        Assert.Equal("synthetic-upstream-outage", error.DiagnosticCode);
    }

    private static SyntheticEnergyDataSource CreateSource(string scenario)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Energy:Mode"] = "Synthetic",
                ["Energy:Scenario"] = scenario
            })
            .Build();

        return new SyntheticEnergyDataSource(
            new EnergyRuntimeConfiguration(configuration),
            new FixedTimeProvider(Now));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

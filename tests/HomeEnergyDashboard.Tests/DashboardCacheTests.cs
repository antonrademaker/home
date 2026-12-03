using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Infrastructure.Data;

namespace HomeEnergyDashboard.Tests;

public sealed class DashboardCacheTests
{
    [Fact]
    public void Failure_keeps_last_successful_area_data_and_retrieval_time_as_stale()
    {
        var cache = new DashboardCache();
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var data = new GridAreaData(
            new Measurement(
                EnergyRole.GridImportPower,
                250m,
                MeasurementUnit.Watt,
                MeasurementAvailability.Available,
                "Synthetic",
                retrievedAt,
                retrievedAt),
            new Measurement(
                EnergyRole.GridExportPower,
                0m,
                MeasurementUnit.Watt,
                MeasurementAvailability.Available,
                "Synthetic",
                retrievedAt,
                retrievedAt));

        cache.SetSuccess(EnergyArea.Grid, data, retrievedAt);
        cache.SetFailure(EnergyArea.Grid, "upstream-request-failed");

        var snapshot = cache.GetSnapshot();
        Assert.Equal(AreaAvailability.Stale, snapshot.Grid.Availability);
        Assert.Equal(retrievedAt, snapshot.Grid.RetrievedAtUtc);
        Assert.Equal("upstream-request-failed", snapshot.Grid.DiagnosticCode);
        Assert.Equal(250m, snapshot.Grid.Data?.ImportPower.Value);
    }

    [Fact]
    public void Failure_in_one_area_does_not_change_other_area_state()
    {
        var cache = new DashboardCache();
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var solar = new SolarAreaData(
            new Measurement(
                EnergyRole.SolarProductionPower,
                800m,
                MeasurementUnit.Watt,
                MeasurementAvailability.Available,
                "Synthetic",
                retrievedAt,
                retrievedAt),
            []);

        cache.SetSuccess(EnergyArea.Solar, solar, retrievedAt);
        cache.SetFailure(EnergyArea.Vehicle, "synthetic-upstream-outage");

        var snapshot = cache.GetSnapshot();
        Assert.Equal(AreaAvailability.Available, snapshot.Solar.Availability);
        Assert.Equal(AreaAvailability.Unavailable, snapshot.Vehicle.Availability);
        Assert.Equal(800m, snapshot.Solar.Data?.ProductionPower.Value);
    }

    [Fact]
    public void Repeated_equal_values_receive_a_new_retrieval_timestamp()
    {
        var cache = new DashboardCache();
        var firstRead = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var secondRead = firstRead.AddMinutes(1);

        cache.SetSuccess(EnergyArea.Grid, CreateGrid(firstRead), firstRead);
        cache.SetSuccess(EnergyArea.Grid, CreateGrid(secondRead), secondRead);

        var snapshot = cache.GetSnapshot();
        Assert.Equal(secondRead, snapshot.Grid.RetrievedAtUtc);
        Assert.Equal(0m, snapshot.Grid.Data?.ImportPower.Value);
    }

    private static GridAreaData CreateGrid(DateTimeOffset at) => new(
        new Measurement(
            EnergyRole.GridImportPower,
            0m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Available,
            "Synthetic",
            at,
            at),
        new Measurement(
            EnergyRole.GridExportPower,
            0m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Available,
            "Synthetic",
            at,
            at));
}

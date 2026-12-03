using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Tests;

public sealed class NormalizedContractTests
{
    [Fact]
    public void Measurement_distinguishes_zero_from_unavailable()
    {
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var zero = new Measurement(
            EnergyRole.GridImportPower,
            0m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Available,
            "synthetic",
            retrievedAt,
            null);
        var unavailable = new Measurement(
            EnergyRole.GridImportPower,
            null,
            MeasurementUnit.Watt,
            MeasurementAvailability.Unavailable,
            "synthetic",
            retrievedAt,
            null);

        Assert.Equal(0m, zero.Value);
        Assert.Equal(MeasurementAvailability.Available, zero.Availability);
        Assert.Null(unavailable.Value);
        Assert.Equal(MeasurementAvailability.Unavailable, unavailable.Availability);
        Assert.Equal(MeasurementUnit.Watt, zero.Unit);
    }

    [Fact]
    public void Measurement_rejects_a_value_marked_unavailable()
    {
        Assert.Throws<ArgumentException>(() => new Measurement(
            EnergyRole.GridImportPower,
            0m,
            MeasurementUnit.Watt,
            MeasurementAvailability.Unavailable,
            "synthetic",
            DateTimeOffset.UtcNow,
            null));
    }

    [Fact]
    public void Forecast_preserves_quantity_and_normalizes_interval_timestamps()
    {
        var forecast = new Forecast(
            EnergyRole.SolarProductionForecast,
            ForecastQuantity.Energy,
            1.25m,
            MeasurementUnit.KilowattHour,
            new DateTimeOffset(2026, 6, 1, 2, 0, 0, TimeSpan.FromHours(2)),
            new DateTimeOffset(2026, 6, 1, 3, 0, 0, TimeSpan.FromHours(2)),
            "synthetic",
            null,
            new DateTimeOffset(2026, 6, 1, 1, 0, 0, TimeSpan.Zero));

        Assert.Equal(ForecastQuantity.Energy, forecast.Quantity);
        Assert.Equal(MeasurementUnit.KilowattHour, forecast.Unit);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), forecast.PeriodStartUtc);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 1, 0, 0, TimeSpan.Zero), forecast.PeriodEndUtc);
        Assert.Null(forecast.GeneratedAtUtc);
    }

    [Fact]
    public void Price_interval_keeps_negative_value_basis_and_distinct_timestamps()
    {
        var sourceTimestamp = new DateTimeOffset(2026, 12, 3, 9, 55, 0, TimeSpan.Zero);
        var retrievedAt = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var interval = new PriceInterval(
            new DateTimeOffset(2026, 12, 3, 11, 0, 0, TimeSpan.FromHours(1)),
            new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.FromHours(1)),
            -0.12m,
            "USD",
            PricingBasis.Wholesale,
            MeasurementAvailability.Available,
            "synthetic",
            sourceTimestamp,
            retrievedAt);

        Assert.Equal(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero), interval.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 0, 0, TimeSpan.Zero), interval.EndUtc);
        Assert.Equal(-0.12m, interval.ValuePerKilowattHour);
        Assert.Equal(PricingBasis.Wholesale, interval.PricingBasis);
        Assert.Equal(sourceTimestamp, interval.SourceTimestampUtc);
        Assert.Equal(retrievedAt, interval.RetrievedAtUtc);
    }

    [Fact]
    public void Unpublished_price_interval_is_explicitly_unavailable()
    {
        var interval = new PriceInterval(
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddHours(1),
            null,
            "USD",
            PricingBasis.Unknown,
            MeasurementAvailability.Unavailable,
            "synthetic",
            null,
            DateTimeOffset.UtcNow);

        Assert.Null(interval.ValuePerKilowattHour);
        Assert.Equal(MeasurementAvailability.Unavailable, interval.Availability);
        Assert.Equal(PricingBasis.Unknown, interval.PricingBasis);
    }
}

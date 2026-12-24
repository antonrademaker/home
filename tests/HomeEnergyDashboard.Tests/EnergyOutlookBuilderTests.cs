using HomeEnergyDashboard.Core.Charts;
using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Tests;

public sealed class EnergyOutlookBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Cheapest_window_uses_the_time_weighted_price_for_a_contiguous_two_hour_period()
    {
        var prices = Series(
            Interval(Now.AddMinutes(-30), Now.AddMinutes(30), 0.8m),
            Interval(Now.AddMinutes(30), Now.AddHours(1.5), 0.2m),
            Interval(Now.AddHours(1.5), Now.AddHours(2.5), 0.3m),
            Interval(Now.AddHours(2.5), Now.AddHours(3.5), 0.1m),
            Interval(Now.AddHours(3.5), Now.AddHours(4.5), 0.4m));

        var outlook = EnergyOutlookBuilder.Build(prices, [], Now);

        Assert.Equal(Now.AddHours(1.5), outlook.CheapestPriceWindow?.StartUtc);
        Assert.Equal(Now.AddHours(3.5), outlook.CheapestPriceWindow?.EndUtc);
        Assert.Equal(0.2m, outlook.CheapestPriceWindow?.AveragePricePerKilowattHour);
        Assert.False(outlook.HasCompletePriceHorizon);
    }

    [Fact]
    public void Full_available_horizon_is_distinguished_from_a_known_partial_horizon()
    {
        var intervals = Enumerable.Range(0, 24)
            .Select(hour => Interval(Now.AddHours(hour), Now.AddHours(hour + 1), 0.2m))
            .ToArray();

        var complete = EnergyOutlookBuilder.Build(Series(intervals), [], Now);
        var incomplete = EnergyOutlookBuilder.Build(Series(intervals[..^1]), [], Now);

        Assert.True(complete.HasCompletePriceHorizon);
        Assert.False(incomplete.HasCompletePriceHorizon);
        Assert.NotNull(incomplete.CheapestPriceWindow);
    }

    [Fact]
    public void Cheapest_window_may_end_at_the_end_of_the_24_hour_horizon()
    {
        var intervals = Enumerable.Range(0, 24)
            .Select(hour => Interval(Now.AddHours(hour), Now.AddHours(hour + 1), hour < 22 ? 0.5m : 0.1m))
            .ToArray();

        var outlook = EnergyOutlookBuilder.Build(Series(intervals), [], Now);

        Assert.Equal(Now.AddHours(22), outlook.CheapestPriceWindow?.StartUtc);
        Assert.Equal(0.1m, outlook.CheapestPriceWindow?.AveragePricePerKilowattHour);
    }

    [Fact]
    public void Cheapest_window_search_includes_starts_where_either_window_edge_meets_a_price_boundary()
    {
        var boundary = Now.AddHours(3);
        var prices = Series(
            Interval(Now, boundary, 0.5m),
            Interval(boundary, boundary.AddHours(1), 0.1m),
            Interval(boundary.AddHours(1), Now.AddHours(24), 0.5m));

        var outlook = EnergyOutlookBuilder.Build(prices, [], Now);

        Assert.Equal(boundary.AddHours(-1), outlook.CheapestPriceWindow?.StartUtc);
        Assert.Equal(0.3m, outlook.CheapestPriceWindow?.AveragePricePerKilowattHour);
    }

    [Fact]
    public void Cheapest_window_search_includes_the_latest_start_in_the_horizon()
    {
        var horizonEnd = Now.AddHours(24);
        var latestStart = horizonEnd.AddHours(-2);
        var prices = Series(
            Interval(Now, latestStart.AddHours(1.5), 0.5m),
            Interval(latestStart.AddHours(1.5), horizonEnd, 0.1m));

        var outlook = EnergyOutlookBuilder.Build(prices, [], Now);

        Assert.Equal(latestStart, outlook.CheapestPriceWindow?.StartUtc);
        Assert.Equal(horizonEnd, outlook.CheapestPriceWindow?.EndUtc);
    }

    [Fact]
    public void Two_hour_window_does_not_bridge_gaps_or_mix_currency_and_pricing_basis()
    {
        var gap = Series(
            Interval(Now, Now.AddHours(1), 0.1m),
            Interval(Now.AddHours(1).AddMinutes(1), Now.AddHours(3), 0.1m));
        var mixedCurrency = Series(
            Interval(Now, Now.AddHours(1), 0.1m),
            Interval(Now.AddHours(1), Now.AddHours(2), 0.1m, currency: "GBP"));
        var mixedBasis = Series(
            Interval(Now, Now.AddHours(1), 0.1m),
            Interval(Now.AddHours(1), Now.AddHours(2), 0.1m, basis: PricingBasis.MarketPreview));

        Assert.Null(EnergyOutlookBuilder.Build(gap, [], Now).CheapestPriceWindow);
        Assert.Null(EnergyOutlookBuilder.Build(mixedCurrency, [], Now).CheapestPriceWindow);
        Assert.Null(EnergyOutlookBuilder.Build(mixedBasis, [], Now).CheapestPriceWindow);
    }

    [Fact]
    public void Solar_peak_uses_the_highest_upcoming_hourly_energy_forecast()
    {
        var forecasts = new[]
        {
            SolarForecast(Now.AddHours(-1), 99m),
            SolarForecast(Now.AddHours(1), 0.5m),
            SolarForecast(Now.AddHours(2), 1.2m),
            SolarForecast(Now.AddHours(3), 1.2m),
            new Forecast(EnergyRole.SolarForecastTomorrow, ForecastQuantity.Energy, 50m,
                MeasurementUnit.KilowattHour, Now.AddHours(4), Now.AddHours(5), "Synthetic", null, Now)
        };

        var outlook = EnergyOutlookBuilder.Build(null, forecasts, Now);

        Assert.Equal(Now.AddHours(2), outlook.SolarPeak?.PeriodStartUtc);
        Assert.Equal(1.2m, outlook.SolarPeak?.Value);
    }

    private static PriceAreaData Series(params PriceInterval[] intervals) =>
        new(intervals, Now.AddHours(24), intervals.LastOrDefault()?.EndUtc);

    private static PriceInterval Interval(
        DateTimeOffset start,
        DateTimeOffset end,
        decimal price,
        string currency = "EUR",
        PricingBasis basis = PricingBasis.ApplicableRetail) =>
        new(start, end, price, currency, basis, MeasurementAvailability.Available, "Synthetic", start, start);

    private static Forecast SolarForecast(DateTimeOffset start, decimal value) =>
        new(EnergyRole.SolarProductionForecast, ForecastQuantity.Energy, value,
            MeasurementUnit.KilowattHour, start, start.AddHours(1), "Synthetic", null, Now);
}

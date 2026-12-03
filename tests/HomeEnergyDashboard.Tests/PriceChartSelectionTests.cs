using HomeEnergyDashboard.Core.Charts;
using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Tests;

public sealed class PriceChartSelectionTests
{
    [Fact]
    public void Rolling_view_uses_exact_boundaries_and_preserves_overlapping_interval_boundaries()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var overlapping = Interval(now.AddMinutes(-30), now.AddMinutes(30), 0.2m);
        var prices = Series(
            now.AddHours(24),
            now.AddHours(24),
            Interval(now.AddHours(-1), now, 0.1m),
            overlapping,
            Interval(now.AddHours(24), now.AddHours(25), 0.3m));

        var selection = PriceChartSelectionBuilder.Build(prices, PricePeriod.Rolling24Hours, now, TimeZoneInfo.Utc);

        Assert.Equal(now, selection.StartUtc);
        Assert.Equal(now.AddHours(24), selection.EndUtc);
        Assert.Equal([overlapping], selection.Intervals);
        Assert.Equal(overlapping.StartUtc, selection.Intervals[0].StartUtc);
        Assert.False(selection.HasIncompleteHorizon);
    }

    [Fact]
    public void Complete_published_prices_remain_complete_after_the_original_request_horizon_elapses()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 5, 0, TimeSpan.Zero);
        var prices = Series(
            now.AddHours(24).AddMinutes(-5),
            now.AddHours(25),
            Interval(now.AddMinutes(-5), now.AddHours(25), 0.2m));

        var selection = PriceChartSelectionBuilder.Build(prices, PricePeriod.Rolling24Hours, now, TimeZoneInfo.Utc);

        Assert.False(selection.HasIncompleteHorizon);
    }

    [Fact]
    public void Cheapest_upcoming_interval_uses_unrounded_values_and_earliest_start_for_ties()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var earliest = Interval(now.AddHours(1), now.AddHours(2), -0.0251m);
        var tie = Interval(now.AddHours(2), now.AddHours(3), -0.0251m);
        var lower = Interval(now.AddHours(3), now.AddHours(4), -0.0252m);
        var prices = Series(now.AddHours(24), now.AddHours(24), earliest, tie, lower);

        var selection = PriceChartSelectionBuilder.Build(prices, PricePeriod.Rolling24Hours, now, TimeZoneInfo.Utc);

        Assert.Equal(lower, selection.CheapestUpcoming);
        Assert.Contains(selection.Intervals, interval => interval.ValuePerKilowattHour < 0);

        var tiedPrices = Series(now.AddHours(24), now.AddHours(24), earliest, tie);
        var tiedSelection = PriceChartSelectionBuilder.Build(
            tiedPrices,
            PricePeriod.Rolling24Hours,
            now,
            TimeZoneInfo.Utc);
        Assert.Equal(earliest, tiedSelection.CheapestUpcoming);
    }

    [Fact]
    public void Elapsed_and_unavailable_intervals_are_not_eligible_for_cheapest()
    {
        var now = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var elapsed = Interval(now.AddHours(-2), now, -1m);
        var unavailable = Interval(
            now,
            now.AddHours(1),
            null,
            MeasurementAvailability.Unavailable);
        var prices = Series(now.AddHours(24), now.AddHours(1), elapsed, unavailable);

        var selection = PriceChartSelectionBuilder.Build(prices, PricePeriod.Rolling24Hours, now, TimeZoneInfo.Utc);

        Assert.Null(selection.CheapestUpcoming);
        Assert.True(selection.HasIncompleteHorizon);
        Assert.Single(selection.Intervals);
    }

    [Fact]
    public void Current_day_view_accounts_for_spring_forward_and_fall_back()
    {
        var displayTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var springNow = new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.FromHours(2));
        var fallNow = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.FromHours(1));

        var spring = PriceChartSelectionBuilder.Build(
            EmptySeries(springNow.AddDays(1)),
            PricePeriod.CurrentDay,
            springNow,
            displayTimeZone);
        var fall = PriceChartSelectionBuilder.Build(
            EmptySeries(fallNow.AddDays(1)),
            PricePeriod.CurrentDay,
            fallNow,
            displayTimeZone);

        Assert.Equal(TimeSpan.FromHours(23), spring.EndUtc - spring.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), spring.StartUtc);
        Assert.Equal(TimeSpan.FromHours(25), fall.EndUtc - fall.StartUtc);
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero), fall.StartUtc);
    }

    [Fact]
    public void Current_day_view_includes_only_intervals_overlapping_the_local_day()
    {
        var displayTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var now = new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.FromHours(2));
        var localDayStart = new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero);
        var localDayEnd = new DateTimeOffset(2026, 3, 29, 22, 0, 0, TimeSpan.Zero);
        var overlapping = Interval(localDayStart.AddMinutes(-30), localDayStart.AddMinutes(30), 0.1m);
        var prices = Series(
            localDayEnd,
            localDayEnd,
            Interval(localDayStart.AddHours(-1), localDayStart, 0.2m),
            overlapping,
            Interval(localDayEnd, localDayEnd.AddHours(1), 0.3m));

        var selection = PriceChartSelectionBuilder.Build(prices, PricePeriod.CurrentDay, now, displayTimeZone);

        Assert.Equal(localDayStart, selection.StartUtc);
        Assert.Equal(localDayEnd, selection.EndUtc);
        Assert.Single(selection.Intervals);
        Assert.Equal(overlapping, selection.Intervals[0]);
    }

    private static PriceAreaData EmptySeries(DateTimeOffset through) =>
        new([], through, through);

    private static PriceAreaData Series(
        DateTimeOffset expectedThrough,
        DateTimeOffset? publishedThrough,
        params PriceInterval[] intervals) =>
        new(intervals, expectedThrough, publishedThrough);

    private static PriceInterval Interval(
        DateTimeOffset start,
        DateTimeOffset end,
        decimal? value,
        MeasurementAvailability availability = MeasurementAvailability.Available) =>
        new(
            start,
            end,
            value,
            "USD",
            PricingBasis.Wholesale,
            availability,
            "Synthetic",
            start,
            start);
}

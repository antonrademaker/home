using HomeEnergyDashboard.Core.Contracts;
using HomeEnergyDashboard.Core.Time;

namespace HomeEnergyDashboard.Core.Charts;

public sealed record PriceChartSelection(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    IReadOnlyList<PriceInterval> Intervals,
    PriceInterval? CheapestUpcoming,
    bool HasIncompleteHorizon);

public static class PriceChartSelectionBuilder
{
    public static PriceChartSelection Build(
        PriceAreaData? prices,
        PricePeriod period,
        DateTimeOffset nowUtc,
        TimeZoneInfo displayTimeZone)
    {
        var now = nowUtc.ToUniversalTime();
        var (start, end) = period switch
        {
            PricePeriod.CurrentDay => GetCurrentDayRange(now, displayTimeZone),
            PricePeriod.Rolling24Hours => (now, now.AddHours(24)),
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        };

        var intervals = prices?.Intervals
            .Where(interval => interval.StartUtc < end && interval.EndUtc > start)
            .OrderBy(interval => interval.StartUtc)
            .ToArray() ?? [];

        var cheapest = intervals
            .Where(interval =>
                interval.ValuePerKilowattHour is not null &&
                interval.Availability != MeasurementAvailability.Unavailable &&
                interval.EndUtc > now)
            .OrderBy(interval => interval.ValuePerKilowattHour)
            .ThenBy(interval => interval.StartUtc)
            .FirstOrDefault();

        var incomplete = prices is null ||
            prices.PublishedThroughUtc is null ||
            prices.PublishedThroughUtc.Value.ToUniversalTime() < end;

        return new PriceChartSelection(start, end, intervals, cheapest, incomplete);
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetCurrentDayRange(
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone)
    {
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, timeZone).Date);
        var nextLocalDate = localDate.AddDays(1);
        return (
            LocalDay.StartUtc(localDate, timeZone),
            LocalDay.StartUtc(nextLocalDate, timeZone));
    }
}

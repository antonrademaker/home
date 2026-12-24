using HomeEnergyDashboard.Core.Contracts;

namespace HomeEnergyDashboard.Core.Charts;

public sealed record PriceWindow(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    decimal AveragePricePerKilowattHour,
    string Currency,
    PricingBasis PricingBasis,
    bool IsStale);

public sealed record EnergyOutlook(
    PriceWindow? CheapestPriceWindow,
    bool HasCompletePriceHorizon,
    Forecast? SolarPeak);

public static class EnergyOutlookBuilder
{
    private static readonly TimeSpan PriceWindowDuration = TimeSpan.FromHours(2);
    private static readonly TimeSpan PriceHorizon = TimeSpan.FromHours(24);

    public static EnergyOutlook Build(
        PriceAreaData? prices,
        IReadOnlyList<Forecast>? solarForecasts,
        DateTimeOffset nowUtc)
    {
        var now = nowUtc.ToUniversalTime();
        return new EnergyOutlook(
            FindCheapestPriceWindow(prices, now),
            HasCompletePriceHorizon(prices, now),
            FindSolarPeak(solarForecasts, now));
    }

    private static PriceWindow? FindCheapestPriceWindow(PriceAreaData? prices, DateTimeOffset now)
    {
        if (prices is null)
        {
            return null;
        }

        var horizonEnd = now.Add(PriceHorizon);
        var intervals = prices.Intervals
            .Where(interval => interval.EndUtc > now && interval.StartUtc < horizonEnd)
            .OrderBy(interval => interval.StartUtc)
            .ToArray();
        var latestStart = horizonEnd - PriceWindowDuration;
        var candidates = intervals
            .SelectMany(interval => new[]
            {
                interval.StartUtc,
                interval.EndUtc,
                interval.StartUtc - PriceWindowDuration,
                interval.EndUtc - PriceWindowDuration
            })
            .Where(start => start >= now && start <= latestStart)
            .Append(now)
            .Append(latestStart)
            .Distinct()
            .Order()
            .Select(start => CalculatePriceWindow(intervals, start))
            .Where(window => window is not null)
            .Select(window => window!)
            .OrderBy(window => window.AveragePricePerKilowattHour)
            .ThenBy(window => window.StartUtc)
            .FirstOrDefault();

        return candidates;
    }

    private static PriceWindow? CalculatePriceWindow(IReadOnlyList<PriceInterval> intervals, DateTimeOffset start)
    {
        var end = start.Add(PriceWindowDuration);
        var cursor = start;
        decimal weightedPrice = 0m;
        string? currency = null;
        PricingBasis? basis = null;
        var isStale = false;

        while (cursor < end)
        {
            var matches = intervals
                .Where(interval => interval.StartUtc <= cursor && interval.EndUtc > cursor)
                .ToArray();
            if (matches.Length != 1)
            {
                return null;
            }

            var interval = matches[0];
            if (interval.ValuePerKilowattHour is not { } value ||
                interval.Availability == MeasurementAvailability.Unavailable ||
                (currency is not null && (!string.Equals(currency, interval.Currency, StringComparison.OrdinalIgnoreCase) ||
                    basis != interval.PricingBasis)))
            {
                return null;
            }

            currency = interval.Currency;
            basis = interval.PricingBasis;
            isStale |= interval.Availability == MeasurementAvailability.Stale;
            var segmentEnd = interval.EndUtc < end ? interval.EndUtc : end;
            weightedPrice += value * (segmentEnd - cursor).Ticks;
            cursor = segmentEnd;
        }

        return currency is not null && basis is { } pricingBasis
            ? new PriceWindow(start, end, weightedPrice / PriceWindowDuration.Ticks, currency, pricingBasis, isStale)
            : null;
    }

    private static bool HasCompletePriceHorizon(PriceAreaData? prices, DateTimeOffset now)
    {
        if (prices?.PublishedThroughUtc is not { } publishedThrough ||
            publishedThrough.ToUniversalTime() < now.Add(PriceHorizon))
        {
            return false;
        }

        var end = now.Add(PriceHorizon);
        var cursor = now;
        while (cursor < end)
        {
            var matches = prices.Intervals
                .Where(interval => interval.StartUtc <= cursor && interval.EndUtc > cursor)
                .ToArray();
            if (matches.Length != 1 ||
                matches[0].Availability != MeasurementAvailability.Available ||
                matches[0].ValuePerKilowattHour is null)
            {
                return false;
            }

            cursor = matches[0].EndUtc < end ? matches[0].EndUtc : end;
        }

        return true;
    }

    private static Forecast? FindSolarPeak(IReadOnlyList<Forecast>? forecasts, DateTimeOffset now) =>
        forecasts?
            .Where(forecast =>
                forecast.Role == EnergyRole.SolarProductionForecast &&
                forecast.Quantity == ForecastQuantity.Energy &&
                forecast.Unit == MeasurementUnit.KilowattHour &&
                forecast.PeriodStartUtc >= now &&
                forecast.PeriodStartUtc < now.Add(PriceHorizon) &&
                forecast.PeriodEndUtc <= now.Add(PriceHorizon))
            .OrderByDescending(forecast => forecast.Value)
            .ThenBy(forecast => forecast.PeriodStartUtc)
            .FirstOrDefault();
}
